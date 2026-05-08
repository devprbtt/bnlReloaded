using System.Text.Json;
using BNLReloadedServer.BaseTypes;
using CouchDB.Driver;
using CouchDB.Driver.Types;

namespace BNLReloadedServer.Database;

public class CardDocument : CouchDocument
{
    // Raw card JSON stored as a JsonElement so CouchDB.NET can round-trip
    // the polymorphic Card hierarchy without a custom discriminator.
    [System.Text.Json.Serialization.JsonPropertyName("type")]
    public string Type { get; set; } = "card";

    [System.Text.Json.Serialization.JsonPropertyName("card_id")]
    public string? CardId { get; set; }

    [System.Text.Json.Serialization.JsonPropertyName("card_data")]
    public JsonElement CardData { get; set; }
}

public static class CatalogueCache
{
    private static CouchDatabase<CardDocument>? _db;

    private static CouchDatabase<CardDocument> Db
    {
        get
        {
            if (_db != null) return _db;
            if (Databases.CouchClient == null)
                throw new InvalidOperationException("CouchClient is not initialized.");
            _db = Databases.CouchClient.GetOrCreateDatabaseAsync<CardDocument>("bnl_catalogue").GetAwaiter().GetResult();
            return _db;
        }
    }

    public static async Task<List<Card>> GetAllCardsAsync()
    {
        var docs = await Db.FindAsync(d => d.Type == "card");
        var cards = new List<Card>();
        foreach (var doc in docs)
        {
            var card = JsonSerializer.Deserialize<Card>(doc.CardData.GetRawText(), JsonHelper.DefaultSerializerSettings);
            if (card != null) cards.Add(card);
        }
        return cards;
    }

    // Seed: bulk-write a list of cards to CouchDB (used by the one-time import tool).
    public static async Task SeedCardsAsync(IEnumerable<Card> cards)
    {
        var docs = cards
            .Where(c => c.Id != null)
            .Select(c => new CardDocument
            {
                Id = $"card:{c.Id}",
                CardId = c.Id,
                CardData = JsonSerializer.SerializeToElement(c, c.GetType(), JsonHelper.DefaultSerializerSettings)
            })
            .ToList();

        await Db.AddOrUpdateRangeAsync(docs);
    }
}
