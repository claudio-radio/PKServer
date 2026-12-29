# PKServer

App web, em container, para ver, guardar e levar entre jogos os Pokémon dos saves de GBA e DS do servidor.
Fork do [PKForge](https://github.com/sofianeelhor/PKForge), sobre o PKHeX.Core. Licença GPLv3, como o original.

O app lista os saves e mostra equipe e caixas. Por padrão, é **somente leitura**.
Com `--escrita`, também move, copia e adapta Pokémon entre jogos e um banco próprio, sempre **em uma cópia dos saves**: o RomM não muda.

## Instalar

```bash
git clone -b visual-azul https://github.com/claudio-radio/PKServer.git
bash PKServer/deploy/instalar.sh
```

O script acha o RomM, copia os saves para `~/pkserver-copias/DATA_HORA` e sobe o app apontando para a cópia.
Os originais só são lidos. Rode de novo para atualizar a cópia; as anteriores ficam.
Com `--verificar`, ele só mostra o que encontrou.

Para configurar à mão, copie `.env.example` para `.env` e use `sudo docker compose up -d --build`.

O endereço aparece no fim: `http://IP-DO-SERVIDOR:8099`.

## Mover Pokémon

```bash
bash PKServer/deploy/instalar.sh --escrita
```

- Cada operação guarda antes uma cópia de todos os arquivos envolvidos. O Histórico desfaz a operação inteira.
- Uma queda no meio é resolvida quando o app volta. Se outro programa mexeu no arquivo nesse intervalo, o app bloqueia os saves e pergunta.
- Para levar o resultado ao jogo, use **Enviar ao RomM**, com o jogo fechado em todos os aparelhos. O save entra como uma versão nova, e as anteriores ficam. Para ligar o botão, crie no RomM uma chave em **Client API Tokens**, com `assets.read` e `assets.write`, e rode `bash PKServer/deploy/instalar.sh --romm`. A chave fica só no `.env` do servidor.
- Sem a chave, use **Baixar save** e envie o arquivo pelo RomM.
- **Busca no RomM:** o app traz sozinho os saves novos, a cada 5 minutos, quando ninguém está usando a página. O botão **Buscar do RomM** traz na hora. A pasta do RomM é montada somente para leitura.
- A mesma busca por comando: `bash PKServer/deploy/instalar.sh --atualizar` traz o que mudou no RomM, sem desfazer o que você mudou no app. Se o mesmo save mudou dos dois lados, ficam os dois, e o do RomM leva "RomM" no nome. Rode sem ninguém usando o app.
- Rodar `--escrita` de novo faz outra cópia, com histórico vazio. A anterior continua em `~/pkserver-copias`. Para só atualizar o app, use `--app`.
- Fica de fora: romhacks que o PKForge não conhece, saves de formato incerto, Pokémon com carta (Mail) e o último Pokémon da equipe que não seja ovo.

Em português, inglês e espanhol: escolha no topo da página. Sem escolha, vale o idioma do navegador.
Os nomes de Pokémon, golpes e itens ficam em inglês, exceto em espanhol. As explicações que vêm do motor continuam em inglês.

## Editar e criar

- **Editar**, no detalhe de qualquer Pokémon: espécie, forma, apelido, nível, natureza, habilidade, item, golpes, PP, IVs, EVs, shiny, sexo, amizade, bola, Pokérus e treinador. Nos jogos originais e no Boundless Black 2, também origem; nos originais, concursos e fitas.
- Vale nos jogos originais, no banco e nas romhacks que o PKForge conhece. O app relê o Pokémon depois e recusa se o jogo não guardou o que você pediu.
- **Marcar vários** lembra os marcados ao trocar de caixa, até 120: curar, IVs, EVs, PP, amizade, shiny, nível, natureza, tornar legal, favoritar ou apagar.
- **Criar Pokémon** em uma vaga vazia, por espécie e nível ou colando um time do Showdown.
- Por jogo: treinador e insígnias, Pokédex, presentes oficiais de evento (DS), sinais da história, papel de parede, banco de itens, análise da equipe em batalha e recursos dos jogos de DS.

## Banco

- Caixas próprias, com nome, em `~/pkserver-banco`. São as mesmas para todas as cópias de saves. **Inclua essa pasta no seu backup.**
- **Copiar caixa**, em cada caixa do jogo, leva a caixa inteira ao banco, nas mesmas posições. No banco, **Copiar caixa para um jogo** faz o contrário.
- Cada Pokémon fica guardado com os bytes exatos que tinha no jogo de origem, de qualquer geração.
- Mover para o banco tira o Pokémon da cópia do save, não do RomM. Se depois você copiar os saves de novo, ele aparece nos dois lugares.

- **Juntar tudo dos meus jogos** copia para o banco o que ainda não está lá, sem mexer nos saves.
- **Lado a lado** mostra uma caixa do jogo e uma do banco: toque no Pokémon e depois na vaga.
- **Etiquetas** e anotação por Pokémon, e **ordenar** uma caixa ou o banco inteiro.
- **Backup do banco** baixa um zip com tudo; restaurar junta, sem repetir nem trocar o que já está lá.
- **Repetidos** lista o mesmo Pokémon em mais de um lugar. Os da mesma linha evolutiva com o mesmo apelido aparecem lado a lado, para você escolher qual fica.
- A **sigla** no canto diz de que jogo ele veio (E, FR, SG…; `*` quando o app não conhece), e o **coração** marca os favoritos.

## Gerações 1 a 9 nas romhacks

- **O que este jogo tem**, na página do save, conta espécies, golpes, habilidades e itens por geração e procura um pelo nome.
- Nas romhacks da família do Seaglass e no Heart and Soul, as tabelas do motor têm as 1025 espécies e os golpes até a geração 9, menos os Z-Moves. O Boundless Black 2 tem as 1025 espécies e parte dos golpes novos.
- **Sortear um time**, em Criar Pokémon, escolhe primeiras formas de uma geração ou de todas.
- A Pokédex conta por geração, só shiny e por forma.

## Adaptar ao jogo de destino

Quando o Pokémon não cabe no outro jogo, o app diz o que falta (golpes, habilidade, item, espécie) e propõe uma versão que cabe.
Você escolhe nível, golpes, habilidade e se volta a uma forma anterior. **Recomeçar no nível 5** ou **no nível 1** prepara o Pokémon para o começo da história.

- Vai sempre uma cópia: o original não muda.
- IVs, natureza e shiny ficam, e dá para escolher outros. Os EVs zeram, a não ser que você marque para manter.
- **Nascido de ovo** (jogos originais de GBA e DS e Boundless Black 2): ele choca no destino, com o seu treinador, no nível 5 (GBA) ou 1 (DS). Nos originais dá para escolher o lugar. A lista de golpes traz os de ovo em destaque.
- Os golpes que ele aprende por nível vêm dos jogos oficiais. Em uma romhack que mudou essa lista, a sugestão é aproximada.
- O resultado serve para jogar, não para passar em verificadores de legalidade.

## O que mais tem

- **Sem `--escrita`:** busca em todos os saves, Pokédex com o que falta e onde conseguir, resumo, mochila, análise de legalidade, comparação entre versões e exportação (`.pk3`, Showdown, zip).
- **Com `--escrita`:** trocar, ordenar e renomear caixas, evoluir por troca, editar, tornar legal, mudar itens e dinheiro, liberar ingressos de evento, acertar o relógio e importar `.pk3`, `.pk4` ou `.pk5` para o banco.

## Romhacks

- As que o PKForge conhece (Emerald Seaglass, Lazarus, Unbound, Radical Red e outras) abrem, e os Pokémon se movem dentro delas e pelo banco.
- Heart and Soul 2.x tem formato próprio: move dentro dela, pelo banco e para os jogos originais. Para o Seaglass, vai pela adaptação.
- Uma romhack nova do mesmo motor, como o Pokémon Journey, só é gravável se o motor reconhecer o formato do save. Se não, abre só para leitura ou não abre.
- Boundless Black 2, de DS, recebe e manda Pokémon. Só foi testado com save sintético.
- Entre duas romhacks do mesmo motor, o Pokémon passa inteiro, mas cada uma pode numerar espécies, golpes e itens novos do seu jeito.
- De uma romhack para um jogo original, o Pokémon é convertido. Golpes que a geração 3 não tem viram golpes que ele aprende por nível, e o app mostra tudo antes.
- De um jogo original para as romhacks da família do Seaglass, ele entra pela adaptação.
- Legalidade, eventos, recursos e itens-chave valem só para os jogos originais. Nas romhacks, o app muda o treinador, o dinheiro e a mochila só onde conhece o formato, e avisa.
- FireRed & LeafGreen+: mochila e dinheiro travados. O autor avisa que mexer neles por fora corrompe o save.

## Mystery Gift

- **GBA:** mais de 200 distribuições da época (Mystery Mew, WISHMKR, Aura Mew, Pokémon Center de Nova York, ovos de evento). São exemplares novos, montados com as regras do PKHeX e conferidos por ele.
- **Itens que abrem lugares:** Eon Ticket, Aurora Ticket, Old Sea Map e Mystic Ticket no GBA; Member Card, Oak's Letter, Azure Flute, Secret Key, Enigma Stone e Liberty Pass no DS. O app grava o item e os sinais que o jogo confere. No FireRed & LeafGreen+ não: lá as ilhas se abrem jogando.
- **DS:** os cartões oficiais do banco do PKHeX. Os filtros acham os da Toys R Us e da GameStop.

## Game Boy (Crystal, Gold e Silver)

- O app abre o save e copia Pokémon para o banco ou, adaptados, para outro jogo. Ele não grava nesses saves.
- O Game Boy não tinha natureza nem habilidade: o app escolhe, e você pode trocar antes.

## Arrastar no computador

- Na página de um jogo, arraste um Pokémon até outra vaga do jogo, da equipe ou do banco. O app mostra a prévia e pergunta se é para mover ou copiar.

## Atalho no Homepage

Cole o conteúdo de [`homepage-services.yaml`](homepage-services.yaml) no `services.yaml` do Homepage.

## Cuidados

- Não há login: qualquer aparelho da rede local ou do Tailscale consegue ver a página. Não abra a porta no roteador.
- O app lê o save feito dentro do jogo (`.sav`, `.srm`, `.sa1`, `.fla`). Save states são ignorados.
- Não coloque saves reais neste repositório: ele é público.

## Verificações

```bash
dotnet run -c Release --project tests/PKServer.Checks
```

Usam só saves sintéticos e também rodam durante o `docker compose build`.

No GitHub, [`pkserver.yml`](../.github/workflows/pkserver.yml) roda os testes, monta a imagem e instala com um RomM de mentira a cada envio. Em um fork, é preciso ativar antes, na aba Actions.

## Ícones e fonte

Vêm da pasta do app original. Autores e origem: [ATTRIBUTION.md](../src/PKForge.App/Resources/Showdown/ATTRIBUTION.md).
Fonte: M PLUS Rounded 1c, licença [OFL](../src/PKServer.Web/wwwroot/fonte/LICENSE.txt).
