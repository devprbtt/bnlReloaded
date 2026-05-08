using System.Text.Json;
using BNLReloadedServer.BaseTypes;
using BNLReloadedServer.ProtocolHelpers;

namespace BNLReloadedServer.Database;

// Seed/import utility — reads cards from JSON or legacy .cdb files and loads them into CouchDB.
// Not used at runtime; call SeedFromJsonAsync or SeedFromCdbAsync once to populate the database.
public static class CatalogueSerialization
{
    private const string DefaultMapImage = "Gui/Maps/arena-block-thumb";
    private const string DefaultLargeMapImage = "Gui/Maps/arena-block-full";

    public static async Task SeedFromJsonAsync(string jsonPath)
    {
        var cards = ReadCardsFromJson(jsonPath);
        await CatalogueCache.SeedCardsAsync(cards);
    }

    public static async Task SeedFromCdbAsync(string cdbPath)
    {
        var cards = ReadCardsFromCdb(cdbPath);
        await CatalogueCache.SeedCardsAsync(cards);
    }

    public static List<Card> ReadCardsFromCdb(string filePath)
    {
        using var reader = new BinaryReader(File.ReadAllBytes(filePath).UnZip());
        reader.ReadByte();
        return reader.ReadList<Card, List<Card>>(Card.ReadVariant);
    }

    public static List<Card> ReadCardsFromJson(string jsonPath)
    {
        var json = File.ReadAllText(jsonPath);
        var deserializedCards = JsonSerializer.Deserialize<List<Card>>(json, JsonHelper.DefaultSerializerSettings);
        if (deserializedCards is null)
        {
            throw new InvalidDataException($"Could not deserialize catalogue json from {jsonPath}");
        }

        deserializedCards.RemoveAll(c => c is CardMapData);

        var existingMaps = deserializedCards
            .OfType<CardMap>()
            .Where(map => map.Id is not null)
            .ToDictionary(map => map.Id!, StringComparer.Ordinal);

        foreach (var map in Databases.MapDatabase.GetMapCards())
        {
            if (map.Id is null) continue;

            if (existingMaps.TryGetValue(map.Id, out var existingMap))
            {
                existingMap.Data = map.Data;
                if (existingMap.Name is null) existingMap.Name = map.Name;
                if (existingMap.Description is null) existingMap.Description = map.Description;
                if (string.IsNullOrWhiteSpace(existingMap.Image)) existingMap.Image = map.Image;
                if (string.IsNullOrWhiteSpace(existingMap.LargeImage)) existingMap.LargeImage = map.LargeImage;
                NormalizeMapCardDisplay(existingMap);
            }
            else
            {
                NormalizeMapCardDisplay(map);
                deserializedCards.Add(map);
                existingMaps[map.Id] = map;
            }
        }

        if (Databases.MapDatabase.GrabExtraMaps() is { } extraMaps)
        {
            foreach (var mapList in deserializedCards.OfType<CardMapList>())
            {
                if (extraMaps.Custom is { Count: > 0 })
                {
                    if (mapList.Custom is not null) mapList.Custom.AddRange(extraMaps.Custom);
                    else mapList.Custom = extraMaps.Custom;
                }
                if (extraMaps.Friendly is { Count: > 0 })
                {
                    if (mapList.Friendly is not null) mapList.Friendly.AddRange(extraMaps.Friendly);
                    else mapList.Friendly = extraMaps.Friendly;
                }
                if (extraMaps.FriendlyNoob is { Count: > 0 })
                {
                    if (mapList.FriendlyNoob is not null) mapList.FriendlyNoob.AddRange(extraMaps.FriendlyNoob);
                    else mapList.FriendlyNoob = extraMaps.FriendlyNoob;
                }
                if (extraMaps.Ranked is { Count: > 0 })
                {
                    if (mapList.Ranked is not null) mapList.Ranked.AddRange(extraMaps.Ranked);
                    else mapList.Ranked = extraMaps.Ranked;
                }
            }
        }

        foreach (var card in deserializedCards)
        {
            card.Key = Catalogue.Key(card.Id ?? string.Empty);
        }

        return deserializedCards;
    }

    private static void NormalizeMapCardDisplay(CardMap map)
    {
        if (string.IsNullOrWhiteSpace(map.Image) || IsExternalImage(map.Image))
            map.Image = DefaultMapImage;
        if (string.IsNullOrWhiteSpace(map.LargeImage) || IsExternalImage(map.LargeImage))
            map.LargeImage = DefaultLargeMapImage;
    }

    private static bool IsExternalImage(string imagePath) =>
        imagePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        imagePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
