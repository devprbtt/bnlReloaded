using BNLReloadedServer.Database;
using BNLReloadedServer.Servers;
using BNLReloadedServer.Service;

var configs = Databases.ConfigDatabase;
var masterMode = configs.IsMaster();
var runServer = configs.DoRunServer();

const int bufferSize = 2000000;  // 2MB

// Initialize CouchDB client before anything else accesses the database.
Databases.InitializeCouchClient(configs.CouchDbHost(), configs.CouchDbUser(), configs.CouchDbPassword());

if (runServer)
{
    MasterServer? server = null;
    if (masterMode)
    {
        server = new MasterServer(configs.MasterIp(), 28100);
        server.OptionSendBufferSize = bufferSize;
        server.OptionReceiveBufferSize = bufferSize;

        server.Start();
    }

    var regionServer = new RegionServer(configs.RegionIp(), 28101);
    regionServer.OptionNoDelay = true;
    regionServer.OptionSendBufferSize = bufferSize;
    regionServer.OptionReceiveBufferSize = bufferSize;
    var regionClient = new RegionClient(configs.MasterHost(), 28100);
    regionClient.OptionNoDelay = true;
    regionClient.OptionSendBufferSize = bufferSize;
    regionClient.OptionReceiveBufferSize = bufferSize;
    var matchServer = new MatchServer(configs.RegionIp(), 28102);
    matchServer.OptionNoDelay = true;
    matchServer.OptionSendBufferSize = bufferSize;
    matchServer.OptionReceiveBufferSize = bufferSize;
    Databases.SetRegionDatabase(new RegionServerDatabase(regionServer, matchServer));

    regionServer.Start();
    regionClient.ConnectAsync();
    matchServer.Start();

    Console.WriteLine("Press Enter to stop the server or '!' to restart the server...");
    try
    {
        while (true)
        {
            if (Databases.ConfigDatabase.DoReadline())
            {
                var line = Console.ReadLine();
                if (string.IsNullOrEmpty(line))
                    break;

                switch (line)
                {
                    case "!":
                    {
                        Console.Write("Server restarting...");
                        server?.Restart();
                        regionServer.Restart();
                        regionClient.Disconnect();
                        regionClient.Reconnect();
                        matchServer.Restart();
                        Console.WriteLine("Done!");
                        break;
                    }
                    case "refreshCdb":
                        if (Databases.Catalogue is ServerCatalogue serverCatalogue)
                        {
                            Console.Write("Refreshing catalogue from CouchDB...");
                            var newCardList = await CatalogueCache.GetAllCardsAsync();
                            serverCatalogue.Replicate(newCardList);
                            var catalogueReplicator = new ServiceCatalogue(new ServerSender(regionServer));
                            catalogueReplicator.SendReplicate(newCardList);
                            Console.WriteLine("Done!");
                        }
                        break;
                }
            }
            else
            {
                Task.Delay(Timeout.InfiniteTimeSpan).Wait();
            }
        }
    }
    finally
    {
        Console.Write("Server stopping...");
        server?.Stop();
        regionServer.Stop();
        regionClient.DisconnectAndStop();
        if (configs.IsMaster())
        {
            Databases.MasterServerDatabase.RemoveRegionServer("master");
        }
        matchServer.Stop();
        Console.WriteLine("Done!");
    }
}
