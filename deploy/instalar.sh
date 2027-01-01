#!/usr/bin/env bash
# Copia os saves do RomM para uma pasta separada e sobe o PKServer apontando para a cópia.
# Nada é escrito no RomM: os saves originais só são lidos.
#
#   bash deploy/instalar.sh            copia os saves e instala ou atualiza o app
#   bash deploy/instalar.sh --escrita    o mesmo, e libera mover Pokémon dentro da cópia
#   bash deploy/instalar.sh --atualizar  traz do RomM o que você jogou depois, sem desfazer o que mudou no app
#   bash deploy/instalar.sh --app        só atualiza o app, mantendo a cópia e o modo atuais
#   bash deploy/instalar.sh --romm       liga o botão Enviar ao RomM; pede uma chave criada no RomM
#   bash deploy/instalar.sh --verificar  só mostra o que encontrou, sem copiar nem instalar
#
# Opcional: ROMM_CONTAINER=nome, PKSERVER_PORT=8099, PKSERVER_COPIAS=/pasta, PKSERVER_BANCO=/pasta
set -euo pipefail

falha() { echo "ERRO: $*" >&2; exit 1; }
[ "$(id -u)" -ne 0 ] || falha "rode sem sudo na frente. O script pede a senha quando precisar."
modo="${1:-}"
case "$modo" in ""|--verificar|--escrita|--atualizar|--app|--romm) ;; *) falha "opção desconhecida: $modo" ;; esac

cd "$(dirname "$0")"
copias="${PKSERVER_COPIAS:-$HOME/pkserver-copias}"
banco="${PKSERVER_BANCO:-$HOME/pkserver-banco}"

command -v docker >/dev/null || falha "não encontrei o docker."
sudo docker compose version >/dev/null 2>&1 || falha "não encontrei o 'docker compose'."

# A pasta dos saves do RomM no servidor, para o app buscar sozinho. Vazia se o RomM não a guarda fora do container.
pasta_do_romm() {
  local base alvo achada="" destino origem maior=0
  base=$(sudo docker exec "$1" sh -c 'printf %s "${ROMM_BASE_PATH:-/romm}"') || return 0
  alvo="$base/assets/users"
  while IFS='|' read -r destino origem; do
    [ -n "$destino" ] || continue
    if [ "$alvo" = "$destino" ] || [ "${alvo#"$destino"/}" != "$alvo" ]; then
      if [ "${#destino}" -gt "$maior" ]; then maior=${#destino}; achada="$origem${alvo#"$destino"}"; fi
    fi
  done < <(sudo docker inspect -f '{{range .Mounts}}{{.Destination}}|{{.Source}}{{println}}{{end}}' "$1")
  if [ -n "$achada" ] && sudo test -d "$achada"; then printf %s "$achada"; fi
}
containers_do_romm() { sudo docker ps --format '{{.Names}} {{.Image}}' | awk 'tolower($2) ~ /(^|\/)romm(:|@|$)/ {print $1}'; }

antiga() { [ ! -f .env ] || sed -n "s/^$1=//p" .env | tail -1; }

if [ "$modo" = --app ] || [ "$modo" = --romm ]; then
  [ -f .env ] || falha "ainda não há instalação. Rode sem --app primeiro."
  porta="$(antiga PKSERVER_PORT)"
  romm="${ROMM_CONTAINER:-$(containers_do_romm)}"
  if [ "$(wc -w <<<"$romm")" -ne 1 ]; then romm=""; fi
  if [ "$modo" = --romm ]; then
    [ -n "$romm" ] || falha "não achei o container do RomM rodando, ou há mais de um. Informe o nome: ROMM_CONTAINER=nome bash deploy/instalar.sh --romm"
    [ "$(antiga DATA_DIR)" ] || falha "o app está só para leitura. Rode com --escrita primeiro."
    rede=$(sudo docker inspect -f '{{range $n, $_ := .NetworkSettings.Networks}}{{println $n}}{{end}}' "$romm" | grep -vxE 'bridge|host|none|' | head -1 || true)
    [ -n "$rede" ] || falha "o RomM não está em uma rede própria do Docker, e o app não teria como falar com ele. Me mande esta linha."
    interna=$(sudo docker exec "$romm" sh -c 'printf %s "${ROMM_PORT:-8080}"')
    chave="${ROMM_CHAVE:-}"
    if [ -z "$chave" ]; then
      echo "Cole a chave criada no RomM (começa com rmm_) e aperte Enter. Ela não aparece na tela."
      read -rs chave </dev/tty; echo
    fi
    case "$chave" in rmm_*) ;; *) falha "isso não parece uma chave do RomM: ela começa com rmm_. Nada mudou." ;; esac
    case "$chave" in *[!A-Za-z0-9_-]*) falha "a chave veio com espaço ou outro caractere estranho. Nada mudou." ;; esac
    sed -i '/^ROMM_URL=/d; /^ROMM_TOKEN=/d; /^ROMM_REDE=/d' .env
    printf 'ROMM_URL=http://%s:%s\nROMM_TOKEN=%s\nROMM_REDE=%s\n' "$romm" "$interna" "$chave" "$rede" >> .env
    chmod 600 .env
  fi
else

# 1. RomM
romm="${ROMM_CONTAINER:-}"
if [ -z "$romm" ]; then
  achados=$(containers_do_romm)
  [ -n "$achados" ] || falha "não achei o container do RomM rodando. Informe o nome: ROMM_CONTAINER=nome bash deploy/instalar.sh"
  [ "$(wc -l <<<"$achados")" -eq 1 ] || falha "achei mais de um RomM: $(xargs <<<"$achados"). Escolha com ROMM_CONTAINER=nome"
  romm="$achados"
fi
no_romm() { sudo docker exec "$romm" sh -c 'cd "${ROMM_BASE_PATH:-/romm}/assets/users" && '"$1"; }
echo "RomM: $romm"

# 2. O que existe lá
lista=$(no_romm 'find . -type f -path "*/saves/*"') || falha "não consegui listar os saves dentro do RomM."
estados=$(no_romm 'find . -type f -path "*/states/*"' | wc -l)
total=$(grep -c . <<<"$lista" || true)
echo "Saves do jogo: $total"
if [ "$total" -gt 0 ]; then sed 's/^/  /' <<<"$lista"; fi
echo "Save states: $estados (o app não lê)"
[ "$total" -gt 0 ] || falha "o RomM ainda não tem nenhum save feito dentro do jogo. Abra o jogo, salve pelo menu dele, saia pelo RomM e rode de novo."
if [ "$modo" = --verificar ]; then exit 0; fi

traz() { no_romm 'find . -type d -name saves -path "./*/saves" -prune -print0 | xargs -0 tar cf -' | tar xf - -C "$1" --no-same-owner; }
# A impressão de cada save como veio do RomM: é o que diz, depois, quem mudou.
impressoes() { (cd "$1" && find . -type f ! -name '.pkserver-*' -print0 | sort -z | xargs -0 -r sha256sum); }

if [ "$modo" = --atualizar ]; then
  destino="$(antiga SAVES_DIR)"
  [ -n "$destino" ] && [ -d "$destino" ] || falha "ainda não há cópia. Rode com --escrita primeiro."
  base="$(antiga DATA_DIR)/origem.sha256"
  [ -f "$base" ] || [ ! -f "$(dirname "$destino")/origem.sha256" ] || mv "$(dirname "$destino")/origem.sha256" "$base"
  [ -f "$base" ] || falha "esta cópia é de uma versão antiga do script. Rode com --escrita para fazer outra."
  novo=$(mktemp -d "$(dirname "$destino")/.novo.XXXXXX")
  trap 'rm -rf "$novo"' EXIT
  traz "$novo"
  chegaram=$(find "$novo" -type f | wc -l)
  [ "$chegaram" -ge "$total" ] || falha "a cópia ficou incompleta ($chegaram de $total). Nada mudou."
  impressao() { sha256sum < "$1" | cut -d' ' -f1; }
  # Troca o arquivo de uma vez: o app nunca vê um save pela metade.
  poe() { mkdir -p "$(dirname "$2")"; cp -p "$1" "$2.pkserver-parte"; mv -f "$2.pkserver-parte" "$2"; }
  novos=0; trocados=0; mantidos=0; duplos=0
  while IFS= read -r -d '' arquivo; do
    nome="${arquivo#"$novo"/}"; aqui="$destino/$nome"
    de_la=$(impressao "$arquivo")
    antes=$(awk -v n="./$nome" 'substr($0, 67) == n {print $1}' "$base")
    if [ ! -f "$aqui" ]; then
      # Um que veio antes e não está mais aqui foi tirado de propósito.
      [ -z "$antes" ] || [ "$antes" != "$de_la" ] || continue
      poe "$arquivo" "$aqui"; novos=$((novos + 1)); continue
    fi
    daqui=$(impressao "$aqui")
    if [ "$daqui" = "$de_la" ]; then continue; fi
    if [ "$de_la" = "$antes" ]; then mantidos=$((mantidos + 1)); continue; fi
    if [ "$daqui" = "$antes" ]; then poe "$arquivo" "$aqui"; trocados=$((trocados + 1)); continue; fi
    # Mudou dos dois lados: ficam os dois.
    pasta_nome="$(dirname "$aqui")"; so_nome="$(basename "$aqui")"
    poe "$arquivo" "$pasta_nome/${so_nome%.*} (RomM $(date +%Y-%m-%d_%H%M%S)).${so_nome##*.}"; duplos=$((duplos + 1))
  done < <(find "$novo" -type f -print0)
  impressoes "$novo" > "$base.parte" && mv -f "$base.parte" "$base"
  echo "Novos: $novos. Atualizados: $trocados. Mudados só no app, mantidos: $mantidos."
  if [ "$duplos" -gt 0 ]; then echo "Mudaram no app e no RomM: $duplos. Ficaram os dois; o do RomM tem \"RomM\" no nome."; fi
  echo "Pronto. Recarregue a página do app."
  exit 0
fi

# 3. Cópia com data e hora. As anteriores ficam.
# O histórico fica ao lado da cópia a que pertence. O banco é um só, para todas.
pasta="$copias/$(date +%Y-%m-%d_%H%M%S)"
destino="$pasta/saves"
mkdir -p "$destino" "$pasta/dados"
chmod 700 "$copias"
traz "$destino"
impressoes "$destino" > "$pasta/dados/origem.sha256"
copiados=$(find "$destino" -type f | wc -l)
[ "$copiados" -ge "$total" ] || falha "a cópia ficou incompleta ($copiados de $total). O app não foi alterado."
echo "Cópia: $destino ($copiados arquivos)"

# 4. Configuração
porta="${PKSERVER_PORT:-$(antiga PKSERVER_PORT)}"
porta="${porta:-8099}"
if ! sudo docker ps --filter name='^pkserver$' --format '{{.Ports}}' | grep -q ":$porta->" \
  && (exec 3<>"/dev/tcp/127.0.0.1/$porta") 2>/dev/null; then
  falha "a porta $porta já está em uso. Escolha outra: PKSERVER_PORT=8100 bash deploy/instalar.sh"
fi
envio="$([ ! -f .env ] || grep -E '^ROMM_(URL|TOKEN|REDE)=' .env || true)"
cat > .env <<EOF
SAVES_DIR=$destino
PKSERVER_PORT=$porta
PUID=$(id -u)
PGID=$(id -g)
EOF
if [ "$modo" = --escrita ]; then
  touch "$destino/.pkserver-copia"
  mkdir -p "$banco"
  chmod 700 "$banco"
  cat >> .env <<EOF
DATA_DIR=$pasta/dados
BANK_DIR=$banco
COMPOSE_FILE=docker-compose.yml:docker-compose.escrita.yml
EOF
  if [ -n "$envio" ]; then printf '%s\n' "$envio" >> .env; fi
fi
chmod 600 .env

fi

# 5. Busca automática no RomM, só na cópia com escrita
if [ "$(antiga DATA_DIR)" ]; then
  dados="$(antiga DATA_DIR)"
  # As versões antigas do script guardavam este arquivo ao lado.
  if [ ! -f "$dados/origem.sha256" ] && [ -f "$(dirname "$dados")/origem.sha256" ]; then mv "$(dirname "$dados")/origem.sha256" "$dados/origem.sha256"; fi
  fonte=""
  if [ -n "$romm" ]; then fonte=$(pasta_do_romm "$romm"); fi
  # Sem o RomM no ar, vale a pasta que já funcionava.
  if [ -z "$romm" ]; then fonte="$(antiga ROMM_DIR)"; fi
  sed -i '/^ROMM_DIR=/d; /^COMPOSE_FILE=/d' .env
  if [ -n "$fonte" ]; then
    enviar=""
    if [ "$(antiga ROMM_TOKEN)" ]; then
      if sudo docker network inspect "$(antiga ROMM_REDE)" >/dev/null 2>&1; then enviar=":docker-compose.enviar.yml"
      else echo "A rede do RomM no Docker mudou, então o envio ficou desligado. Para religar: bash deploy/instalar.sh --romm"; fi
    fi
    printf 'ROMM_DIR=%s\nCOMPOSE_FILE=docker-compose.yml:docker-compose.escrita.yml:docker-compose.romm.yml%s\n' "$fonte" "$enviar" >> .env
  else
    echo "COMPOSE_FILE=docker-compose.yml:docker-compose.escrita.yml" >> .env
    echo "Não achei a pasta do RomM no servidor. O app funciona, mas a busca continua por comando: --atualizar"
  fi
fi

# 6. App
[ -f ../external/PKHeX/PKHeX.Core/PKHeX.Core.csproj ] || git -C .. submodule update --init --depth 1
echo "Construindo a imagem. A primeira vez demora alguns minutos."
sudo docker compose up -d --build

responde() {
  (
    exec 3<>"/dev/tcp/127.0.0.1/$porta" || exit 1
    printf 'GET /health HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3
    timeout 3 grep -q '^ok' <&3
  ) 2>/dev/null
}
for _ in $(seq 30); do
  if responde; then
    echo
    if [ "$(antiga COMPOSE_FILE)" ]; then echo "Modo: mover Pokémon na cópia."; else echo "Modo: somente leitura."; fi
    if [ "$(antiga ROMM_DIR)" ]; then
      fechados=$(sudo docker exec pkserver sh -c 'find /romm -type f -path "*/saves/*" ! -readable 2>&1 | wc -l')
      if [ "$fechados" = 0 ]; then echo "Busca no RomM: ligada, a cada 5 minutos e pelo botão da página."
      else echo "Busca no RomM: o app não tem permissão para ler $fechados arquivos. Me mande esta linha."; fi
    fi
    if [[ "$(antiga COMPOSE_FILE)" == *enviar* ]]; then
      teste=$( (exec 3<>"/dev/tcp/127.0.0.1/$porta"; printf 'GET /romm/teste HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3; timeout 35 cat <&3) 2>/dev/null | tr -d '\r' | sed '1,/^$/d' )
      if [ "$teste" = ok ]; then echo "Envio ao RomM: ligado, só quando você toca no botão."
      else echo "Envio ao RomM: não funcionou. ${teste:-Sem resposta.}"; fi
    else echo "Envio ao RomM: desligado. Para ligar: bash deploy/instalar.sh --romm"
    fi
    versao=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' ../src/PKServer.Web/PKServer.Web.csproj 2>/dev/null || true)
    echo "Pronto. PKServer $versao. Abra no navegador:"
    echo "  http://$(hostname -I | awk '{print $1}'):$porta"
    ts=$(tailscale ip -4 2>/dev/null | head -1 || true)
    if [ -n "$ts" ]; then echo "  http://$ts:$porta (Tailscale)"; fi
    exit 0
  fi
  sleep 1
done
sudo docker compose logs --tail 30
falha "o app não respondeu. Mande as linhas acima."
