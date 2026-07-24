using System.Numerics;
using BNLReloadedServer.BaseTypes;
using BNLReloadedServer.Database;
using BNLReloadedServer.ProtocolHelpers;

namespace BNLReloadedServer.ServerTypes;

/// <summary>
/// Offline bot mode AI. Bots are server-driven players: they act through the exact same
/// zone entry points a real client uses (ReceivedMoveRequest / ReceivedCastRequest /
/// ReceivedHit / ReceivedEventBroadcast), so damage, ammo, projectiles, effects,
/// animations and stats all flow through the normal pipeline.
/// </summary>
public partial class GameZone
{
    private const int TicksForBotAi = 100 / TickRate; // ~10 AI ticks per second
    private const float BotAiDeltaSeconds = 0.1f;
    private const float BotEngageRange = 18f;
    private const float BotPreferredCombatRange = 9f;
    private const float BotSeparationRange = 2.2f;

    private static ulong _botShotIdCounter = 0xB07_0000_0000UL;

    private readonly Dictionary<uint, BotAiState> _botAis = new();
    private readonly List<BotDelayedHit> _botDelayedHits = [];

    private sealed class BotAiState
    {
        public float AimError;
        public float HitChance;
        public HeroClassType Role = HeroClassType.Skills;
        public List<Vector3s> Path = [];
        public int PathIndex;
        public DateTimeOffset NextPathAttempt = DateTimeOffset.MinValue;
        public DateTimeOffset NextShot = DateTimeOffset.MinValue;
        public ulong MoveTime;
        public readonly Random Rng = new();

        // Per-bot personality: a persistent flank/lane offset regenerated periodically so
        // each bot approaches targets from its own angle instead of stacking.
        public Vector3 FlankOffset;
        public DateTimeOffset NextFlankChange = DateTimeOffset.MinValue;
        public int TargetSalt;

        // Stuck detection.
        public Vector3 StuckAnchor;
        public DateTimeOffset StuckSince = DateTimeOffset.MinValue;
    }

    private readonly record struct BotDelayedHit(DateTimeOffset ResolveAt, ulong ShotId, HitData Hit);

    public void RegisterBot(uint playerId, string difficulty, Key heroKey)
    {
        var state = new BotAiState();
        switch (difficulty.ToLowerInvariant())
        {
            case "easy":
                state.AimError = 1.6f;
                state.HitChance = 0.35f;
                break;
            case "hard":
                state.AimError = 0.35f;
                state.HitChance = 0.8f;
                break;
            default:
                state.AimError = 0.9f;
                state.HitChance = 0.55f;
                break;
        }

        var heroCard = Databases.Catalogue.GetCard<CardUnit>(heroKey);
        if ((heroCard?.Data as UnitDataPlayer)?.Class.GetCard<CardHeroClass>()?.Type is { } role)
            state.Role = role;

        state.TargetSalt = state.Rng.Next(1000);
        _botAis[playerId] = state;
    }

    private void TickBots()
    {
        ResolveBotDelayedHits();

        if (_botAis.Count == 0)
            return;

        var phase = _zoneData.Phase?.PhaseType;
        if (phase is null or ZonePhaseType.Waiting or ZonePhaseType.TutorialInit)
            return;
        var buildPhase = phase is ZonePhaseType.Build or ZonePhaseType.Build2;

        foreach (var (botId, ai) in _botAis)
        {
            try
            {
                TickBot(botId, ai, buildPhase);
            }
            catch (Exception e)
            {
                Console.WriteLine($"Bot {botId} AI tick failed: {e.Message}");
            }
        }
    }

    private void ResolveBotDelayedHits()
    {
        if (_botDelayedHits.Count == 0)
            return;

        var now = DateTimeOffset.Now;
        for (var i = _botDelayedHits.Count - 1; i >= 0; i--)
        {
            var pending = _botDelayedHits[i];
            if (now < pending.ResolveAt)
                continue;

            _botDelayedHits.RemoveAt(i);
            try
            {
                ReceivedHit((ulong)now.ToUnixTimeMilliseconds(), new Dictionary<ulong, HitData> { [pending.ShotId] = pending.Hit });
            }
            catch (Exception e)
            {
                Console.WriteLine($"Bot delayed hit failed: {e.Message}");
            }
        }
    }

    private void TickBot(uint botId, BotAiState ai, bool buildPhase)
    {
        if (!_playerIdToUnitId.TryGetValue(botId, out var unitId) ||
            !_playerUnits.TryGetValue(unitId, out var unit))
        {
            return;
        }

        if (unit.IsDead || !unit.IsActive)
        {
            // Spawn selections can be reset (e.g. a spawn point gets blocked); real players
            // re-pick in the UI — bots re-pick their team default so auto-respawn works.
            if (unit.IsDead && _zoneData.PlayerSpawnPoints.GetValueOrDefault(botId) is null)
            {
                var spawnId = _defaultSpawnId[(int)unit.Team];
                if (spawnId != 0 && _zoneData.SpawnPoints.TryGetValue(spawnId, out var sp) && sp.Lock == SpawnPointLockType.Free)
                {
                    _zoneData.UpdatePlayerSelectedSpawn(botId, spawnId);
                }
            }
            return;
        }

        BotEnsureCombatGear(unit);
        BotRefreshPersonality(ai);

        var myPos = unit.Transform.Position;
        var enemyTeam = OppositeTeam(unit.Team);

        // Nearby enemy heroes always take priority over objective work, so bots defend
        // themselves and their objectives when actually under attack.
        Unit? target = null;
        var bestScore = float.MaxValue;
        var targetDist = float.MaxValue;
        foreach (var other in _playerUnits.Values)
        {
            if (other.IsDead || !other.IsActive || other.Team == unit.Team)
                continue;
            var d = Vector3.Distance(myPos, other.Transform.Position);
            var score = d + (other.Id ^ (uint)ai.TargetSalt) % 7;
            if (score < bestScore)
            {
                bestScore = score;
                targetDist = d;
                target = other;
            }
        }

        if (target != null && targetDist <= BotEngageRange && BotHasLineOfSight(unit, target))
        {
            BotEngage(botId, ai, unit, target, targetDist);
            return;
        }

        // Our objectives under attack anywhere on the map: everyone breaks off to help,
        // regardless of role — this is the "defend the cube" behaviour.
        var threatenedObjective = FindThreatenedObjective(unit.Team, enemyTeam);
        if (threatenedObjective != null)
        {
            var goal = threatenedObjective.GetMidpoint() + ai.FlankOffset + BotSeparation(unit);
            BotCheckStuck(ai, unit);
            BotMoveToward(ai, unit, goal);
            return;
        }

        // No immediate threat: pursue this bot's role. Skills hunts enemy heroes,
        // Brawn pushes the enemy objective, Brains sticks near our own objective/base
        // (still available for building/support once that lands).
        Vector3 roamGoal;
        if (buildPhase)
        {
            roamGoal = GetBotTeamAnchor(unit.Team) + ai.FlankOffset;
        }
        else if (ai.Role == HeroClassType.Brawn && FindNearestObjective(enemyTeam, myPos) is { } enemyObjective)
        {
            roamGoal = enemyObjective.GetMidpoint() + ai.FlankOffset;
        }
        else if (ai.Role == HeroClassType.Brains && FindNearestObjective(unit.Team, myPos) is { } ownObjective)
        {
            roamGoal = ownObjective.GetMidpoint() + ai.FlankOffset;
        }
        else if (target != null)
        {
            // Skills (and anyone else with a known enemy) actively closes the distance
            // instead of waiting at spawn for someone to wander into engage range.
            roamGoal = target.Transform.Position + ai.FlankOffset;
        }
        else if (FindNearestObjective(enemyTeam, myPos) is { } fallbackObjective)
        {
            roamGoal = fallbackObjective.GetMidpoint() + ai.FlankOffset;
        }
        else
        {
            roamGoal = GetBotTeamAnchor(enemyTeam) + ai.FlankOffset;
        }

        roamGoal += BotSeparation(unit);
        BotCheckStuck(ai, unit);
        BotMoveToward(ai, unit, roamGoal);
    }

    // Our own objective/base unit that's missing health, i.e. actively under attack.
    private Unit? FindThreatenedObjective(TeamType myTeam, TeamType enemyTeam)
    {
        Unit? best = null;
        var bestHealthPct = 1.0;
        foreach (var u in _units.Values)
        {
            if (u.IsDead || u.Team != myTeam || u.UnitCard is not { IsObjective: true })
                continue;
            if (u.HealthPercentage >= 0.999f)
                continue; // full health — not under attack

            if (u.HealthPercentage < bestHealthPct)
            {
                bestHealthPct = u.HealthPercentage;
                best = u;
            }
        }

        return best;
    }

    private Unit? FindNearestObjective(TeamType team, Vector3 from)
    {
        Unit? best = null;
        var bestDist = float.MaxValue;
        foreach (var u in _units.Values)
        {
            if (u.IsDead || u.Team != team || u.UnitCard is not { IsObjective: true })
                continue;
            var d = Vector3.Distance(from, u.Transform.Position);
            if (d < bestDist)
            {
                bestDist = d;
                best = u;
            }
        }

        return best;
    }

    private void BotRefreshPersonality(BotAiState ai)
    {
        if (DateTimeOffset.Now < ai.NextFlankChange)
            return;

        ai.NextFlankChange = DateTimeOffset.Now.AddSeconds(8 + ai.Rng.NextDouble() * 8);
        var angle = (float)(ai.Rng.NextDouble() * Math.PI * 2);
        var radius = 3f + (float)ai.Rng.NextDouble() * 5f;
        ai.FlankOffset = new Vector3(MathF.Cos(angle) * radius, 0f, MathF.Sin(angle) * radius);
    }

    // Steer away from nearby friendly bots so they don't clump into one stack.
    private Vector3 BotSeparation(Unit unit)
    {
        var push = Vector3.Zero;
        foreach (var (otherBotId, _) in _botAis)
        {
            if (!_playerIdToUnitId.TryGetValue(otherBotId, out var otherUnitId) ||
                otherUnitId == unit.Id ||
                !_playerUnits.TryGetValue(otherUnitId, out var other) ||
                other.IsDead || other.Team != unit.Team)
            {
                continue;
            }

            var delta = unit.Transform.Position - other.Transform.Position;
            delta.Y = 0;
            var dist = delta.Length();
            if (dist is > 0.01f and < BotSeparationRange)
            {
                push += Vector3.Normalize(delta) * (BotSeparationRange - dist) * 2f;
            }
        }

        return push;
    }

    private void BotCheckStuck(BotAiState ai, Unit unit)
    {
        var pos = unit.Transform.Position;
        if (Vector3.Distance(pos, ai.StuckAnchor) > 0.6f)
        {
            ai.StuckAnchor = pos;
            ai.StuckSince = DateTimeOffset.Now;
            return;
        }

        if ((DateTimeOffset.Now - ai.StuckSince).TotalSeconds < 2.5)
            return;

        // Stuck: throw away the path, pick a new flank angle immediately, and allow an
        // immediate repath. The climb-capable pathfinder usually finds a way over.
        ai.Path.Clear();
        ai.PathIndex = 0;
        ai.NextPathAttempt = DateTimeOffset.MinValue;
        ai.NextFlankChange = DateTimeOffset.MinValue;
        ai.StuckSince = DateTimeOffset.Now;
    }

    private static TeamType OppositeTeam(TeamType team) =>
        team == TeamType.Team1 ? TeamType.Team2 : TeamType.Team1;

    private static float BotToolRange(Tool? tool) => tool switch
    {
        ToolShot t => t.Range,
        ToolBurst t => t.Range,
        ToolSpinup t => t.Range,
        ToolMelee t => t.Range,
        ToolCharge t => t.MaxOptions?.Range ?? t.MinOptions?.Range ?? 12f,
        _ => 12f
    };

    private static ToolBullet? BotToolBullet(Tool? tool) => tool switch
    {
        ToolShot t => t.Bullet,
        ToolSpinup t => t.Bullet,
        ToolBurst { Bullet.Count: > 0 } t => t.Bullet[0],
        ToolCharge t => t.MaxOptions?.Bullet ?? t.MinOptions?.Bullet,
        _ => null
    };

    // The real per-shot cadence from the CDB (pre-attack windup + attack/cycle time),
    // e.g. Nigel's sniper rifle has a long AttackTime — bots must respect it instead of
    // firing on a flat difficulty timer.
    private static float BotToolCycleTime(Tool? tool)
    {
        var timing = tool switch
        {
            ToolShot t => t.Timing,
            ToolBurst t => t.Timing,
            ToolSpinup t => t.Timing,
            _ => null
        };

        if (timing == null)
            return 0.5f; // conservative default for tools with no explicit timing (e.g. melee)

        return (timing.PreAttackTime ?? 0f) + timing.AttackTime;
    }

    // Gear 0 is always the dig tool — the real weapons are the later slots.
    private static IEnumerable<GearData> BotWeaponGears(Unit unit) =>
        unit.Gears.Skip(1).Where(g => g.Tools.ElementAtOrDefault(0)?.Tool is not (null or ToolBuild));

    // Pick the best weapon for the current target distance: in-range beats out-of-range,
    // loaded beats empty, then longer range wins. This is what alternates bots between
    // their primary and secondary naturally (e.g. rifle at range, shotgun up close).
    private static GearData? BotSelectWeapon(Unit unit, float distance)
    {
        GearData? best = null;
        var bestScore = float.MinValue;
        foreach (var gear in BotWeaponGears(unit))
        {
            var tool = gear.Tools[0].Tool;
            var range = BotToolRange(tool);
            var score = 0f;
            if (range >= distance) score += 1000f;
            if (gear.Tools[0].IsEnoughAmmoToUse()) score += 500f;
            score += range;

            if (score > bestScore)
            {
                bestScore = score;
                best = gear;
            }
        }

        return best;
    }

    private static void BotEnsureCombatGear(Unit unit)
    {
        // Default stance while roaming: hold the primary weapon, never the dig tool.
        var current = unit.CurrentGear;
        if (current != null && BotWeaponGears(unit).Any(g => g.Key == current.Key))
            return;

        var weapon = BotSelectWeapon(unit, 15f);
        if (weapon != null)
            unit.SetGear(weapon.Key);
    }

    private Vector3 GetBotTeamAnchor(TeamType team)
    {
        var spawnId = _defaultSpawnId[(int)team];
        return _mapSpawnPoints.TryGetValue(spawnId, out var spawn)
            ? spawn.Position
            : Vector3.Zero;
    }

    // ── combat ────────────────────────────────────────────────────────────────

    private void BotEngage(uint botId, BotAiState ai, Unit unit, Unit target, float distance)
    {
        // Keep a comfortable range while fighting, approaching on this bot's flank angle.
        if (distance > BotPreferredCombatRange)
        {
            BotMoveToward(ai, unit, target.Transform.Position + ai.FlankOffset * 0.5f, faceOverride: target.GetMidpoint());
        }
        else
        {
            // Stand and face the target (send a facing-only move so clients see the turn).
            BotStepTo(ai, unit, unit.Transform.Position, target.GetMidpoint(), alreadyStepped: true);
        }

        var now = DateTimeOffset.Now;
        if (now < ai.NextShot)
            return;

        // Choose the weapon that fits the current distance (primary vs secondary).
        var weapon = BotSelectWeapon(unit, distance);
        if (weapon == null)
            return;
        if (unit.CurrentGear?.Key != weapon.Key)
        {
            unit.SetGear(weapon.Key);
            ai.NextShot = now.AddSeconds(0.5f); // gear switch time
            return;
        }

        var tool = weapon.Tools.ElementAtOrDefault(0);
        if (tool == null)
            return;

        // Never fire (or resolve hits) beyond the weapon's actual range.
        var weaponRange = BotToolRange(tool.Tool);
        if (distance > weaponRange)
            return;

        if (!tool.IsEnoughAmmoToUse())
        {
            // Reload through the normal pipeline (broadcast so clients play the animation).
            if (unit.CurrentGear?.IsPossibleToReload() ?? false)
            {
                _unbufferedZone.SendDoStartReload(unit.Id);
                unit.ReloadAmmo();
                _unbufferedZone.SendDoEndReload(unit.Id);
            }
            ai.NextShot = now.AddSeconds(1.5f);
            return;
        }

        // Respect the weapon's real cadence from the CDB — this is what stops e.g. Nigel's
        // sniper rifle from firing far faster than the live game allows. A tiny per-shot
        // jitter (scaled by difficulty) keeps bots from firing in perfect lockstep without
        // ever firing faster than the tool actually allows.
        var cycleTime = BotToolCycleTime(tool.Tool);
        var jitter = (float)ai.Rng.NextDouble() * ai.AimError * 0.05f;
        ai.NextShot = now.AddSeconds(Math.Max(0.05f, cycleTime + jitter));

        var eye = unit.GetMidpoint();
        var aimError = new Vector3(
            (float)(ai.Rng.NextDouble() * 2 - 1) * ai.AimError,
            (float)(ai.Rng.NextDouble() * 2 - 1) * ai.AimError * 0.4f,
            (float)(ai.Rng.NextDouble() * 2 - 1) * ai.AimError);
        var aim = target.GetMidpoint() + aimError;

        var bullet = BotToolBullet(tool.Tool);
        var shotId = _botShotIdCounter++;
        var cast = new CastData
        {
            ToolIndex = 0,
            ShotPos = eye,
            Shots = [new ShotData { ShotId = shotId, TargetPos = aim }]
        };

        // Unit-projectile weapons (rockets, grenades...): hand the server the real
        // projectile speed from the CDB — it spawns and simulates an actual projectile
        // unit that travels and detonates by itself. No manual hit at all.
        if (bullet is ToolBulletUnitProjectile unitProjectile)
        {
            cast.UnitProjectileSpeed = unitProjectile.GetSpeed(0f);
            ReceivedCastRequest(botId, cast);
            BotBroadcastFireAnimation(unit);
            return;
        }

        ReceivedCastRequest(botId, cast);
        BotBroadcastFireAnimation(unit);

        if (ai.Rng.NextDouble() >= ai.HitChance)
            return;

        var dir = Vector3.Normalize(target.GetMidpoint() - eye);
        var hit = new HitData
        {
            InsidePoint = target.GetMidpoint(),
            Normal = new Vector3s((short)MathF.Round(-dir.X), (short)MathF.Round(-dir.Y), (short)MathF.Round(-dir.Z)),
            TargetId = target.Id,
            Crit = false
        };

        // Client-simulated projectiles (arcing shells etc): honor the CDB travel time
        // by resolving the hit after distance / bullet speed, like a real flight.
        if (bullet is ToolBulletProjectile projectile && projectile.GetSpeed(0f) is > 0.1f and var speed)
        {
            _botDelayedHits.Add(new BotDelayedHit(now.AddSeconds(distance / speed), shotId, hit));
            return;
        }

        // Hitscan: instant, exactly like a client raycast report.
        ReceivedHit((ulong)now.ToUnixTimeMilliseconds(), new Dictionary<ulong, HitData> { [shotId] = hit });
    }

    // Real clients broadcast a ToolFire zone event with each shot — it drives the fire
    // animation and gunshot audio on every client. Do the same for bots.
    private void BotBroadcastFireAnimation(Unit unit)
    {
        try
        {
            ReceivedEventBroadcast(new ZoneEventToolFire { UnitId = unit.Id, ToolIndex = 0 });
        }
        catch (Exception e)
        {
            Console.WriteLine($"Bot fire animation broadcast failed: {e.Message}");
        }
    }

    private bool BotHasLineOfSight(Unit from, Unit to)
    {
        var start = from.GetMidpoint();
        var end = to.GetMidpoint();
        var delta = end - start;
        var length = delta.Length();
        if (length < 0.5f)
            return true;

        var step = delta / length * 0.5f;
        var steps = (int)(length / 0.5f);
        var probe = start;
        for (var i = 1; i < steps; i++)
        {
            probe += step;
            var block = (Vector3s)probe;
            if (MapBinary.ContainsBlock(block) && !MapBinary[block].IsPassable)
                return false;
        }

        return true;
    }

    // ── movement ──────────────────────────────────────────────────────────────

    private void BotMoveToward(BotAiState ai, Unit unit, Vector3 goal, Vector3? faceOverride = null)
    {
        var myPos = unit.Transform.Position;
        if (Vector3.Distance(myPos, goal) < 1.2f)
            return;

        // Follow / refresh the current path.
        if (ai.Path.Count == 0 || ai.PathIndex >= ai.Path.Count)
        {
            if (DateTimeOffset.Now >= ai.NextPathAttempt)
            {
                ai.Path = BotFindPath((Vector3s)myPos, (Vector3s)goal) ?? [];
                ai.PathIndex = 0;
                if (ai.Path.Count <= 1)
                {
                    ai.Path.Clear();
                    // Stagger repath times per bot so they don't all recompute in sync.
                    ai.NextPathAttempt = DateTimeOffset.Now.AddSeconds(1.5 + ai.Rng.NextDouble());
                }
            }

            if (ai.Path.Count == 0)
            {
                BotMoveDirect(ai, unit, goal, faceOverride);
                return;
            }
        }

        var nextNode = ai.Path[ai.PathIndex];
        var nextWorld = new Vector3(nextNode.x + 0.5f, nextNode.y + 0.05f, nextNode.z + 0.5f);
        if (Vector3.Distance(myPos, nextWorld) < 0.6f)
        {
            ai.PathIndex++;
            if (ai.PathIndex >= ai.Path.Count)
                return;
            nextNode = ai.Path[ai.PathIndex];
            nextWorld = new Vector3(nextNode.x + 0.5f, nextNode.y + 0.05f, nextNode.z + 0.5f);
        }

        // Climbing a ledge (the pathfinder's IsClimb nodes, mirroring W+Space[+Shift]):
        // step straight up onto it rather than letting BotStepTo's normal horizontal
        // stride try to walk into the wall face first.
        var isClimbStep = nextWorld.Y > myPos.Y + 0.5f;
        BotStepTo(ai, unit, nextWorld, faceOverride, isJump: isClimbStep);
    }

    private void BotMoveDirect(BotAiState ai, Unit unit, Vector3 goal, Vector3? faceOverride)
    {
        var myPos = unit.Transform.Position;
        var flat = goal - myPos;
        flat.Y = 0;
        if (flat.LengthSquared() < 0.25f)
            return;

        var speed = BotMoveSpeed(unit, sprinting: true);
        var next = myPos + Vector3.Normalize(flat) * speed * BotAiDeltaSeconds;
        var climbing = false;

        // Voxel collision at feet and head; sprinting lets heroes climb obstacles up to
        // two blocks high, so try one- then two-block step-ups before giving up.
        if (BotIsSolidAt(next + Vector3.UnitY * 0.1f) || BotIsSolidAt(next + Vector3.UnitY * 1.2f))
        {
            var stepped = false;
            for (var up = 1; up <= 2; up++)
            {
                var candidate = next + Vector3.UnitY * up;
                if (!BotIsSolidAt(candidate + Vector3.UnitY * 0.1f) && !BotIsSolidAt(candidate + Vector3.UnitY * 1.2f))
                {
                    next = candidate;
                    stepped = true;
                    climbing = true;
                    break;
                }
            }

            if (!stepped)
                return;
        }

        next = BotApplyGravity(next);
        BotStepTo(ai, unit, next, faceOverride, alreadyStepped: true, isJump: climbing);
    }

    private void BotStepTo(BotAiState ai, Unit unit, Vector3 target, Vector3? faceOverride, bool alreadyStepped = false, bool isJump = false)
    {
        var myPos = unit.Transform.Position;
        var sprinting = faceOverride == null; // roam/travel = sprint; combat = walk
        var speed = BotMoveSpeed(unit, sprinting);
        var next = target;
        if (!alreadyStepped)
        {
            var delta = target - myPos;
            // A climb cannot move diagonally through the face of its supporting block.
            // First rise at the launch X/Z until the bot's feet clear the ledge, then let
            // the following ticks move horizontally onto it. Previously the normalized
            // 3-D step entered the solid riser while still below its top, so collision
            // invalidated every stair/climb path before IsJump could make any progress.
            if (isJump && target.Y > myPos.Y + 0.06f)
                delta = new Vector3(0f, target.Y - myPos.Y, 0f);
            var maxStep = speed * BotAiDeltaSeconds;
            if (delta.Length() > maxStep)
                next = myPos + Vector3.Normalize(delta) * maxStep;
            else
                next = myPos + delta;
            // A climb waypoint is the server-side equivalent of holding W+Space+Shift.
            // Applying gravity in the same 100 ms step used to subtract 0.9 units after
            // adding only ~0.4 units of upward motion, so the bot could never gain height
            // and repeatedly ran into the wall. Keep gravity off while ascending toward
            // the computed ledge; normal gravity resumes as soon as the waypoint is level
            // or below the bot.
            if (!isJump)
                next = BotApplyGravity(next);
        }

        // Path nodes are voxel centres, but heroes have width. Checking only the centre
        // lets diagonal/sprinting movement put shoulders and eventually the centre inside
        // an adjacent solid block. Try sliding along either free axis; if neither is clear,
        // invalidate the route so the next tick searches around the obstruction.
        if (!BotPositionClear(next))
        {
            var slideX = new Vector3(next.X, myPos.Y, myPos.Z);
            var slideZ = new Vector3(myPos.X, myPos.Y, next.Z);
            if (BotPositionClear(slideX))
                next = slideX;
            else if (BotPositionClear(slideZ))
                next = slideZ;
            else
            {
                ai.Path.Clear();
                ai.PathIndex = 0;
                ai.NextPathAttempt = DateTimeOffset.MinValue;
                return;
            }
        }

        var moveDir = next - myPos;
        var faceDir = (faceOverride ?? next) - myPos;
        faceDir.Y = 0;

        var moving = moveDir.LengthSquared() > 0.0001f;
        var transform = new ZoneTransform
        {
            Position = next,
            IsSprint = moving && (sprinting || isJump),
            // IsJump has no server-side physics (BaseTypes/Unit.cs never reads it) — it's
            // purely a client animation cue, same as a real player's Space bar. The actual
            // climb is done by moving Position onto the ledge directly (matches what
            // BotFindPath's climb nodes computed as reachable); this flag just makes the
            // client play the jump animation instead of a flat slide up the wall face.
            IsJump = isJump,
            NoInterpolation = false
        };

        if (faceDir.LengthSquared() > 0.0001f)
        {
            var yaw = MathF.Atan2(faceDir.X, faceDir.Z);
            transform.Rotation = ZoneTransformHelper.ToVector3s(Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
        }

        if (moving)
        {
            // GetLocalVelocity() is added directly to Position for client-side extrapolation
            // (Unit.cs) — it is a WORLD-space offset, not relative to Rotation. Sending a
            // constant (0,0,speed) here regardless of the real movement direction is what
            // made bots appear to face one way while sliding/shooting another, including
            // looking like they ran backwards whenever moveDir opposed faceDir (e.g.
            // strafing toward a flank point while facing a combat target). Send the actual
            // world-space velocity so extrapolation always agrees with Position/Rotation.
            transform.LocalVelocity = ZoneTransformHelper.ToVector3s(moveDir / BotAiDeltaSeconds);
        }

        var nowMs = (ulong)DateTimeOffset.Now.ToUnixTimeMilliseconds();
        ai.MoveTime = Math.Max(ai.MoveTime + 1, nowMs);
        ReceivedMoveRequest(unit.Id, ai.MoveTime, transform);
    }

    private static float BotMoveSpeed(Unit unit, bool sprinting)
    {
        var data = unit.UnitCard?.Data as UnitDataPlayer;
        var run = data?.RunSpeed is { } r and > 0f ? r : 5.5f;
        if (!sprinting)
            return run;
        return data?.SprintSpeed is { } s and > 0f ? s : run * 1.4f;
    }

    private bool BotIsSolidAt(Vector3 pos)
    {
        var block = (Vector3s)pos;
        return MapBinary.ContainsBlock(block) && !MapBinary[block].IsPassable;
    }

    private bool BotPositionClear(Vector3 pos)
    {
        const float radius = 0.24f;
        ReadOnlySpan<float> offsets = [-radius, radius];
        foreach (var xOffset in offsets)
        foreach (var zOffset in offsets)
        {
            var sample = pos + new Vector3(xOffset, 0.1f, zOffset);
            if (BotIsSolidAt(sample) || BotIsSolidAt(sample + Vector3.UnitY * 1.65f))
                return false;
        }

        return true;
    }

    private Vector3 BotApplyGravity(Vector3 pos)
    {
        var ground = BotGroundYBelow(pos);
        if (ground <= -999f)
            return pos;

        if (pos.Y > ground + 0.06f)
            pos.Y = MathF.Max(ground + 0.05f, pos.Y - 9f * BotAiDeltaSeconds);
        else if (pos.Y < ground)
            pos.Y = ground + 0.05f;
        return pos;
    }

    private float BotGroundYBelow(Vector3 pos)
    {
        var x = (short)MathF.Floor(pos.X);
        var z = (short)MathF.Floor(pos.Z);
        var startY = Math.Min(MapBinary.SizeY - 1, (int)MathF.Floor(pos.Y));
        for (var y = startY; y >= 0; y--)
        {
            var probe = new Vector3s(x, (short)y, z);
            if (!MapBinary.ContainsBlock(probe))
                continue;

            var block = MapBinary[probe];
            if (!block.IsPassable)
                return y + 1f;

            // Cut slopes are passable voxels, but still provide a floor. Derive the
            // surface from their four top-corner bits and bilinearly interpolate at the
            // bot's actual X/Z location. A fixed 0.5 height only works at the exact centre:
            // it made bots run horizontally through the high side or hover at the low side.
            if (block.Card.IsVisualSlope && block.VData != 0)
                return y + BotSlopeHeight(block.VData, pos.X - x, pos.Z - z);
        }

        return -1000f;
    }

    private static float BotSlopeHeight(ushort slopeData, float localX, float localZ)
    {
        var data = (byte)slopeData;
        localX = Math.Clamp(localX, 0f, 1f);
        localZ = Math.Clamp(localZ, 0f, 1f);

        var h00 = SlopeBuilder.IsCorner(BlockCorner.C010, data) ? 1f : 0f;
        var h10 = SlopeBuilder.IsCorner(BlockCorner.C110, data) ? 1f : 0f;
        var h01 = SlopeBuilder.IsCorner(BlockCorner.C011, data) ? 1f : 0f;
        var h11 = SlopeBuilder.IsCorner(BlockCorner.C111, data) ? 1f : 0f;
        var near = h00 + (h10 - h00) * localX;
        var far = h01 + (h11 - h01) * localX;
        return near + (far - near) * localZ;
    }

    // Bounded A* over the voxel grid; returns a best-effort partial path toward the goal.
    // Air chains of up to three nodes are allowed from a grounded node — enough for the
    // two-block sprint-climb heroes can do — but never longer (no flying).
    private List<Vector3s>? BotFindPath(Vector3s start, Vector3s goal)
    {
        const int maxExpansions = 600;

        // Cap the search distance to bound cost; path toward a waypoint.
        var startV = new Vector3(start.x, start.y, start.z);
        var goalV = new Vector3(goal.x, goal.y, goal.z);
        if (Vector3.Distance(startV, goalV) > 24f)
        {
            goalV = startV + Vector3.Normalize(goalV - startV) * 24f;
            goal = new Vector3s((short)goalV.X, (short)goalV.Y, (short)goalV.Z);
        }

        Vector3s[] dirs =
        [
            new(0, 0, 1), new(0, 0, -1), new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0)
        ];

        var open = new List<BotPathNode>();
        var seen = new HashSet<Vector3s>();
        var startNode = new BotPathNode { Pos = start, AirSteps = 0, G = 0f, H = Vector3.Distance(startV, goalV) };
        open.Add(startNode);
        seen.Add(start);

        var best = startNode;
        var expansions = 0;

        while (open.Count > 0 && expansions++ < maxExpansions)
        {
            var bi = 0;
            for (var i = 1; i < open.Count; i++)
                if (open[i].F < open[bi].F)
                    bi = i;
            var cur = open[bi];
            open.RemoveAt(bi);

            if (cur.H < best.H)
                best = cur;
            if (cur.Pos == goal)
            {
                best = cur;
                break;
            }

            foreach (var dir in dirs)
            {
                var next = new Vector3s((short)(cur.Pos.x + dir.x), (short)(cur.Pos.y + dir.y), (short)(cur.Pos.z + dir.z));
                var isHorizontal = dir.y == 0;

                // Sprint-jumping (W+Space[+Shift]) lets heroes climb a 1- or 2-block wall
                // directly ahead instead of walking around it. Without this, any wall taller
                // than one block has no single-step neighbor at all, so the search simply
                // can't route past it and a bot walking that path stalls against the wall
                // forever (the old direct-move fallback could climb, but it only ran when no
                // path existed — once a path existed right up to the wall, it always won and
                // never climbed). Try the flat step first, then +1 and +2 climbed variants of
                // the same horizontal move, and take whichever is actually open.
                if (isHorizontal && (!MapBinary.ContainsBlock(next) || !MapBinary[next].IsPassable))
                {
                    var climbed = TryFindClimbStep(cur.Pos, next);
                    if (climbed == null)
                        continue;
                    next = climbed.Value;
                }

                if (!seen.Add(next))
                    continue;
                if (!MapBinary.ContainsBlock(next) || !MapBinary[next].IsPassable)
                    continue;
                if (!BotPositionClear(new Vector3(next.x + 0.5f, next.y + 0.05f, next.z + 0.5f)))
                    continue;

                var below = new Vector3s(next.x, (short)(next.y - 1), next.z);
                var grounded = MapBinary.ContainsBlock(below) && !MapBinary[below].IsPassable;
                var airSteps = grounded ? 0 : cur.AirSteps + 1;
                if (airSteps > 3)
                    continue;

                var isClimb = isHorizontal && next.y > cur.Pos.y;
                open.Add(new BotPathNode
                {
                    Pos = next,
                    From = cur,
                    AirSteps = airSteps,
                    IsClimb = isClimb,
                    // Climbing costs a bit more than a flat step so the search still prefers
                    // flat ground when it's available, but never so much that it gives up and
                    // treats the wall as impassable.
                    G = cur.G + (grounded ? (isClimb ? 1.5f : 1f) : 3f),
                    H = Vector3.Distance(new Vector3(next.x, next.y, next.z), goalV)
                });
            }
        }

        if (best == startNode)
            return null;

        var path = new List<Vector3s>();
        for (var node = best; node != null; node = node.From)
            path.Add(node.Pos);
        path.Reverse();
        return path;
    }

    // Given a blocked flat step from `from` to the horizontally-adjacent `blockedNext`,
    // find the lowest of +1/+2 climb variants that's actually open (destination cell and
    // the cell above it both passable) and has solid footing to land on. Mirrors what
    // sprint-jumping (W+Space[+Shift]) lets a real player clear.
    private Vector3s? TryFindClimbStep(Vector3s from, Vector3s blockedNext)
    {
        for (short up = 1; up <= 2; up++)
        {
            var candidate = new Vector3s(blockedNext.x, (short)(blockedNext.y + up), blockedNext.z);
            if (!MapBinary.ContainsBlock(candidate) || !MapBinary[candidate].IsPassable)
                continue;

            var headroom = new Vector3s(candidate.x, (short)(candidate.y + 1), candidate.z);
            if (MapBinary.ContainsBlock(headroom) && !MapBinary[headroom].IsPassable)
                continue;

            // Need clearance directly above the starting cell too, or the hero can't get
            // enough height to clear the ledge in the first place.
            var launchClearance = new Vector3s(from.x, (short)(from.y + up), from.z);
            if (MapBinary.ContainsBlock(launchClearance) && !MapBinary[launchClearance].IsPassable)
                continue;

            var landingBelow = new Vector3s(candidate.x, (short)(candidate.y - 1), candidate.z);
            if (MapBinary.ContainsBlock(landingBelow) && !MapBinary[landingBelow].IsPassable)
                return candidate;
        }

        return null;
    }

    private sealed class BotPathNode
    {
        public Vector3s Pos;
        public BotPathNode? From;
        public int AirSteps;
        public bool IsClimb;
        public float G;
        public float H;
        public float F => G + H;
    }
}
