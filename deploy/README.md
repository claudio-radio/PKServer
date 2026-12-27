# PKServer

App web, em container, para ver os Pokémon dos saves de GBA guardados no servidor.
Fork do [PKForge](https://github.com/sofianeelhor/PKForge), sobre o PKHeX.Core. Licença GPLv3, como o original.

O app lista os saves e mostra equipe e caixas. Por padrão, é **somente leitura**.
Com `--escrita`, também move Pokémon entre vagas, jogos e um banco, sempre **em uma cópia dos saves**: o RomM não muda.

## Instalar

```bash
git clone -b recursos-extras https://github.com/claudio-radio/PKServer.git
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
- Para levar o resultado ao jogo, use **Baixar save** e envie o arquivo pelo RomM, com o jogo fechado em todos os aparelhos.
- Rodar `--escrita` de novo faz outra cópia, com banco e histórico vazios. A anterior continua em `~/pkserver-copias`. Para só atualizar o app, use `--app`.
- Fica de fora: romhacks que o PKForge não conhece, saves de formato incerto, Pokémon com carta (Mail) e o último Pokémon da equipe que não seja ovo.

## O que mais tem

- **Sem `--escrita`:** busca em todos os saves, Pokédex com o que falta e onde conseguir, resumo, mochila, análise de legalidade, comparação entre versões e exportação (`.pk3`, Showdown, zip).
- **Com `--escrita`:** trocar, ordenar e renomear caixas, evoluir por troca, editar, tornar legal, mudar itens e dinheiro, liberar ingressos de evento, acertar o relógio e importar `.pk3` para o banco.

## Romhacks

- As que o PKForge conhece (Emerald Seaglass, Lazarus, Unbound, Radical Red e outras) abrem, e os Pokémon se movem dentro delas e pelo banco.
- Heart and Soul 2.x tem formato próprio: move dentro dela, pelo banco e para os jogos originais, mas não para o Seaglass.
- Uma romhack nova do mesmo motor, como o Pokémon Journey, só é gravável se o motor reconhecer o formato do save. Se não, abre só para leitura ou não abre.
- Romhacks de DS, como Boundless Black 2, ficam em somente leitura.
- Entre duas romhacks do mesmo motor, o Pokémon passa inteiro, mas cada uma pode numerar espécies, golpes e itens novos do seu jeito.
- De uma romhack para um jogo original, o Pokémon é convertido. Golpes que a geração 3 não tem viram golpes que ele aprende por nível, e o app mostra tudo antes.
- De um jogo original para as romhacks da família do Seaglass, não entra: o motor do PKForge não faz esse caminho.
- Edição, mochila e legalidade valem só para os jogos originais.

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
