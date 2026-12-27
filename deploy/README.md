# PKServer

App web, em container, para ver os Pokémon dos saves de GBA guardados no servidor.
Fork do [PKForge](https://github.com/sofianeelhor/PKForge), sobre o PKHeX.Core. Licença GPLv3, como o original.

**Etapas 1 e 2: somente leitura.** O app não tem código de gravação e a pasta de saves é montada com `:ro`.

## Instalar

```bash
git clone -b etapa-1-leitura https://github.com/claudio-radio/PKServer.git
bash PKServer/deploy/instalar.sh
```

O script acha o RomM, copia os saves para `~/pkserver-copias/DATA_HORA` e sobe o app apontando para a cópia.
Os originais só são lidos. Rode de novo para atualizar a cópia; as anteriores ficam.
Com `--verificar`, ele só mostra o que encontrou.

Para configurar à mão, copie `.env.example` para `.env` e use `sudo docker compose up -d --build`.

O endereço aparece no fim: `http://IP-DO-SERVIDOR:8099`.

## Cuidados

- Não há login: qualquer aparelho da rede local ou do Tailscale consegue ver a página. Não abra a porta no roteador.
- O app lê o save feito dentro do jogo (`.sav`, `.srm`, `.sa1`, `.fla`). Save states são ignorados.
- Não coloque saves reais neste repositório: ele é público.

## Verificações

```bash
dotnet run -c Release --project tests/PKServer.Checks
```

Usam só saves sintéticos e também rodam durante o `docker compose build`.
