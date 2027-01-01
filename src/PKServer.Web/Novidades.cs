using System.Reflection;

namespace PKServer.Web;

/// <summary>O número da versão, que vem do projeto, e o que mudou em cada uma, da mais nova para a mais antiga.</summary>
public static class Novidades
{
    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    public static readonly (string Version, string Date, string[] Changes)[] All =
    [
        ("0.2.6", "01/01/2027",
        [
            "Escolher golpe: seções de ovo, nível, TM e tutor, nessa ordem. As romhacks também mostram os golpes de TM.",
        ]),
        ("0.2.5", "01/01/2027",
        [
            "Mochila: ordenar cada bolso por tipo, nome ou quantidade.",
        ]),
        ("0.2.4", "01/01/2027",
        [
            "Banco: títulos alinhados com a seta, e menus que mostram o texto inteiro.",
        ]),
        ("0.2.3", "01/01/2027",
        [
            "Platinum Emerald: mudar e acrescentar itens, bolas e frutas na mochila.",
            "Platinum Emerald: dar um item para o Pokémon segurar.",
        ]),
        ("0.2.2", "01/01/2027",
        [
            "Golpes: escolha com busca, tipo, força e como ele aprende, no lugar da lista enorme.",
            "Legalidade: diz qual golpe está errado e leva direto ao lugar de mudar cada coisa.",
            "Platinum Emerald: a mochila aparece, só para ver por enquanto.",
            "iPhone: baixar um arquivo não prende mais o app em uma tela sem volta.",
        ]),
        ("0.2.1", "31/12/2026",
        [
            "O app avisa se há mudanças não gravadas na edição e pergunta antes de descartar.",
            "Marcar vários: segure e arraste o dedo. O botão mostra quantos estão marcados.",
            "Banco e Pokédex mais enxutos: o que se usa menos fica em partes que abrem e fecham.",
            "O número da versão aparece no fim da tela inicial.",
        ]),
        ("0.2.0", "31/12/2026",
        [
            "Arrastar Pokémon com o dedo e mapa das caixas.",
            "Copiar e mover direto entre dois jogos.",
            "Edição em partes que abrem e fecham, e topo corrigido no iPhone.",
        ]),
    ];
}
