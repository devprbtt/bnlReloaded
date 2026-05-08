using System.Collections.Frozen;
using BNLReloadedServer.BaseTypes;

namespace BNLReloadedServer.Database;

public class ServerCatalogue : Catalogue
{
    private FrozenDictionary<Key, Card> _db;

    public ServerCatalogue()
    {
        var cards = CatalogueCache.GetAllCardsAsync().GetAwaiter().GetResult();
        _db = BuildDictionary(cards);
    }

    public override Card? GetCard(Key key) => _db.GetValueOrDefault(key);

    public override IEnumerable<Card> All => _db.Values;

    public void Replicate(List<Card> cards)
    {
        _db = BuildDictionary(cards);
        Replicated = true;
    }

    public void UpdateCard(Card card)
    {
        if (card.Id == null) return;
        var tempDict = new Dictionary<Key, Card>(_db, KeyEqualityComparer.Instance);
        card.Key = Key(card.Id);
        tempDict[card.Key] = card;
        _db = tempDict.ToFrozenDictionary();
    }

    public void RemoveCard(string id)
    {
        var tempDict = new Dictionary<Key, Card>(_db, KeyEqualityComparer.Instance);
        tempDict.Remove(Key(id));
        _db = tempDict.ToFrozenDictionary();
    }

    private static FrozenDictionary<Key, Card> BuildDictionary(List<Card> cards)
    {
        var dict = new Dictionary<Key, Card>(KeyEqualityComparer.Instance);
        foreach (var card in cards)
        {
            if (card.Id == null) continue;
            card.Key = Key(card.Id);
            dict.TryAdd(card.Key, card);
        }
        return dict.ToFrozenDictionary();
    }
}
