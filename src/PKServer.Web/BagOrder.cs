using PKForge.Domain;

namespace PKServer.Web;

/// <summary>As ordens da mochila. Por tipo, os itens ficam em grupos pelo que fazem. O grupo vem do nome em inglês,
/// porque o número de cada item muda de um jogo para outro.</summary>
public static class BagOrder
{
    private static readonly string[][] Groups =
    [
        // Cura
        ["Potion", "Super Potion", "Hyper Potion", "Max Potion", "Full Restore", "Revive", "Max Revive", "Fresh Water", "Soda Pop", "Lemonade", "Moomoo Milk", "Energy Powder", "Energy Root", "Heal Powder", "Revival Herb",
            "Antidote", "Paralyze Heal", "Parlyz Heal", "Burn Heal", "Ice Heal", "Awakening", "Full Heal", "Berry Juice", "Sacred Ash", "Lava Cookie", "Old Gateau", "Rage Candy Bar", "Casteliacone", "Lumiose Galette", "Shalour Sable", "Big Malasada", "Sweet Heart", "Pewter Crunchies"],
        // PP
        ["Ether", "Max Ether", "Elixir", "Max Elixir"],
        // Treino
        ["HP Up", "Protein", "Iron", "Calcium", "Zinc", "Carbos", "PP Up", "PP Max", "Rare Candy", "Ability Capsule", "Ability Patch", "Bottle Cap", "Gold Bottle Cap"],
        // Exploração
        ["Repel", "Super Repel", "Max Repel", "Escape Rope", "Honey", "Black Flute", "White Flute", "Blue Flute", "Yellow Flute", "Red Flute"],
        // Batalha
        ["X Attack", "X Defense", "X Defend", "X Sp. Atk", "X Sp. Def", "X Special", "X Speed", "X Accuracy", "Dire Hit", "Guard Spec.", "Poké Doll", "Fluffy Tail", "Poké Toy"],
        // Evolução
        ["Fire Stone", "Water Stone", "Thunder Stone", "Leaf Stone", "Ice Stone", "Sun Stone", "Moon Stone", "Shiny Stone", "Dusk Stone", "Dawn Stone", "Oval Stone", "King's Rock", "Metal Coat", "Dragon Scale", "Upgrade", "Dubious Disc",
            "Protector", "Electirizer", "Magmarizer", "Reaper Cloth", "Razor Claw", "Razor Fang", "Deep Sea Tooth", "Deep Sea Scale", "Prism Scale", "Sachet", "Whipped Dream", "Linking Cord"],
        // Segurar: tudo o que não está nos outros grupos.
        [],
        // Vender
        ["Nugget", "Big Nugget", "Tiny Mushroom", "Big Mushroom", "Balm Mushroom", "Pearl", "Big Pearl", "Pearl String", "Stardust", "Star Piece", "Comet Shard", "Rare Bone",
            "Relic Copper", "Relic Silver", "Relic Gold", "Relic Vase", "Relic Band", "Relic Statue", "Relic Crown"],
        // Coleção
        ["Shoal Salt", "Shoal Shell", "Red Shard", "Blue Shard", "Yellow Shard", "Green Shard", "Heart Scale", "Odd Keystone", "Helix Fossil", "Dome Fossil", "Old Amber", "Root Fossil", "Claw Fossil", "Armor Fossil", "Skull Fossil",
            "Cover Fossil", "Plume Fossil", "Jaw Fossil", "Sail Fossil", "Growth Mulch", "Damp Mulch", "Stable Mulch", "Gooey Mulch"],
    ];

    private const int Hold = 6;
    private static readonly Dictionary<string, int> Kinds = Groups.SelectMany((names, kind) => names.Select(name => (Key: Key(name), kind))).ToDictionary(x => x.Key, x => x.kind);

    // "EnergyPowder" e "Energy Powder" são o mesmo item, escrito como cada geração escreve.
    private static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    public static int Kind(string name) => name.EndsWith(" Mail", StringComparison.Ordinal) ? Groups.Length
        : name.EndsWith(" Mint", StringComparison.Ordinal) || name.StartsWith("Exp. Candy", StringComparison.Ordinal) ? 2
        : Kinds.GetValueOrDefault(Key(name), Hold);

    /// <summary>Se faz sentido ordenar o bolso. Os jogos originais arrumam sozinhos as TMs e as frutas.</summary>
    public static bool Fits(SaveEntry entry, string pouch) => pouch.ToLowerInvariant() switch
    {
        "keyitems" or "key items" or "tmhms" or "tms" => false,
        "berries" => !Mover.IsVanilla(entry),
        _ => true,
    };

    public static Comparison<BagItem>? By(string order, Func<int, string> name) => order switch
    {
        "tipo" => (a, b) => Kind(name(a.Id)).CompareTo(Kind(name(b.Id))) is not 0 and var kind ? kind : a.Id.CompareTo(b.Id),
        "nome" => (a, b) => string.Compare(name(a.Id), name(b.Id), StringComparison.OrdinalIgnoreCase),
        "quantidade" => (a, b) => b.Count.CompareTo(a.Count) is not 0 and var count ? count : a.Id.CompareTo(b.Id),
        _ => null,
    };
}
