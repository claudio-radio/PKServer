#!/usr/bin/env bash
# Copia os saves do RomM para uma pasta separada e sobe o PKServer apontando para a cópia.
# Nada é escrito no RomM: os saves originais só são lidos.
#
#   bash deploy/instalar.sh            copia os saves e instala ou atualiza o app
#   bash deploy/instalar.sh --verificar  só mostra o que encontrou, sem copiar nem instalar
#
# Opcional: ROMM_CONTAINER=nome, PKSERVER_PORT=8099, PKSERVER_COPIAS=/pasta
set -euo pipefail

falha() { echo "ERRO: $*" >&2; exit 1; }
[ "$(id -u)" -ne 0 ] || falha "rode sem sudo na frente. O script pede a senha quando precisar."
case "${1:-}" in ""|--verificar) ;; *) falha "opção desconhecida: $1" ;; esac

cd "$(dirname "$0")"
copias="${PKSERVER_COPIAS:-$HOME/pkserver-copias}"

command -v docker >/dev/null || falha "não encontrei o docker."
sudo docker compose version >/dev/null 2>&1 || falha "não encontrei o 'docker compose'."

# 1. RomM
romm="${ROMM_CONTAINER:-}"
if [ -z "$romm" ]; then
  achados=$(sudo docker ps --format '{{.Names}} {{.Image}}' | awk 'tolower($2) ~ /(^|\/)romm(:|@|$)/ {print $1}')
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
if [ "${1:-}" = --verificar ]; then exit 0; fi

# 3. Cópia com data e hora. As anteriores ficam.
destino="$copias/$(date +%Y-%m-%d_%H%M%S)"
mkdir -p "$destino"
chmod 700 "$copias"
no_romm 'find . -type d -name saves -path "./*/saves" -prune -print0 | xargs -0 tar cf -' | tar xf - -C "$destino" --no-same-owner
copiados=$(find "$destino" -type f | wc -l)
[ "$copiados" -ge "$total" ] || falha "a cópia ficou incompleta ($copiados de $total). O app não foi alterado."
echo "Cópia: $destino ($copiados arquivos)"

# 4. Configuração
antiga() { [ ! -f .env ] || sed -n "s/^$1=//p" .env | tail -1; }
porta="${PKSERVER_PORT:-$(antiga PKSERVER_PORT)}"
porta="${porta:-8099}"
if ! sudo docker ps --filter name='^pkserver$' --format '{{.Ports}}' | grep -q ":$porta->" \
  && (exec 3<>"/dev/tcp/127.0.0.1/$porta") 2>/dev/null; then
  falha "a porta $porta já está em uso. Escolha outra: PKSERVER_PORT=8100 bash deploy/instalar.sh"
fi
cat > .env <<EOF
SAVES_DIR=$destino
PKSERVER_PORT=$porta
PUID=$(id -u)
PGID=$(id -g)
EOF

# 5. App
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
    echo "Pronto. Abra no navegador:"
    echo "  http://$(hostname -I | awk '{print $1}'):$porta"
    ts=$(tailscale ip -4 2>/dev/null | head -1 || true)
    if [ -n "$ts" ]; then echo "  http://$ts:$porta (Tailscale)"; fi
    exit 0
  fi
  sleep 1
done
sudo docker compose logs --tail 30
falha "o app não respondeu. Mande as linhas acima."
