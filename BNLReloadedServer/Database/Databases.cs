using CouchDB.Driver;
using Moserware.Skills;

namespace BNLReloadedServer.Database;

public static class Databases
{
    public const double DefaultMean = 25.0;
    public const double DefaultSd = 25.0 / 3.0;
    public const double DefaultBeta = 25.0 / 6.0;
    public const double DefaultDynamicFactor = 1.0 / 12.0;

    public static string BaseFolderPath { get; } = ResolveBaseFolderPath();
    public static string ConfigsFolderPath { get; } = Path.Combine(BaseFolderPath, "Configs");
    public static string ConfigsFilePath { get; } = Path.Combine(ConfigsFolderPath, "configs.json");
    public static string CacheFolderPath { get; } = Path.Combine(BaseFolderPath, "Cache");

    public static CouchClient? CouchClient { get; private set; }

    private static readonly Lazy<IPlayerDatabase> LazyPlayer = new(() => new PlayerDatabase());
    private static readonly Lazy<IMasterServerDatabase> LazyServer = new(() =>
    {
        if (CouchClient == null)
            throw new InvalidOperationException("CouchClient must be initialized before accessing MasterServerDatabase. Call Databases.InitializeCouchClient() first.");
        return new MasterServerDatabase(CouchClient);
    });
    private static readonly Lazy<Catalogue> LazyCatalogue = new(() => new ServerCatalogue());
    private static readonly Lazy<IMapDatabase> LazyMapDatabase = new(() => new MapDatabase());
    private static readonly Lazy<IConfigDatabase> LazyConfigDatabase = new(() => new ConfigDatabase());

    public static IPlayerDatabase PlayerDatabase => LazyPlayer.Value;
    public static IMapDatabase MapDatabase => LazyMapDatabase.Value;
    public static IConfigDatabase ConfigDatabase => LazyConfigDatabase.Value;
    public static IMasterServerDatabase MasterServerDatabase => LazyServer.Value;
    public static IRegionServerDatabase RegionServerDatabase { get; private set; }
    public static Catalogue Catalogue => LazyCatalogue.Value;
    public static GameInfo DefaultGameInfo { get; } = new(DefaultMean, DefaultSd, DefaultBeta, DefaultDynamicFactor, 0);

    public static void InitializeCouchClient(string host, string user, string password)
    {
        CouchClient = new CouchClient(host, builder =>
            builder.UseBasicAuthentication(user, password));
    }

    public static void SetRegionDatabase(IRegionServerDatabase regionServerDatabase) =>
        RegionServerDatabase = regionServerDatabase;

    private static string ResolveBaseFolderPath()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            var configsPath = Path.Combine(current.FullName, "Configs", "configs.json");
            if (File.Exists(configsPath))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
