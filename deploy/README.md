# PKServer

App web, em container, para ver os Pokémon dos saves de GBA guardados no servidor.
Fork do [PKForge](https://github.com/sofianeelhor/PKForge), sobre o PKHeX.Core. Licença GPLv3, como o original.

**Etapa 1: somente leitura.** O app não tem código de gravação e a pasta de saves é montada com `:ro`.

## Instalar

```bash
git clone --recurse-submodules -b etapa-1-leitura https://github.com/claudio-radio/PKServer.git
cd PKServer/deploy
cp .env.example .env
nano .env
sudo docker compose up -d --build
```

Abra `http://IP-DO-SERVIDOR:8099`.

## Cuidados

- Não há login: qualquer aparelho da rede local ou do Tailscale consegue ver a página. Não abra a porta no roteador.
- O app lê o save feito dentro do jogo (`.sav`, `.srm`, `.sa1`, `.fla`). Save states são ignorados.
- Não coloque saves reais neste repositório: ele é público.

## Verificações

```bash
dotnet run -c Release --project tests/PKServer.Checks
```

Usam só saves sintéticos e também rodam durante o `docker compose build`.
