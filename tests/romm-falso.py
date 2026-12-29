"""O pedaço da API do RomM 5.5 que o app usa, para os testes: python3 romm-falso.py /romm/assets/users 8080"""
import datetime, email.parser, email.policy, http.server, json, os, re, sys, urllib.parse

BASE, PORT = sys.argv[1], int(sys.argv[2])
KEY, USER, FILES = "rmm_teste", "teste", []


class Romm(http.server.BaseHTTPRequestHandler):
    def reply(self, code, body, kind="application/json"):
        self.send_response(code)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def allowed(self):
        if self.headers.get("Authorization") == f"Bearer {KEY}":
            return True
        self.reply(403, b"{}")
        return False

    def do_GET(self):
        if not self.allowed():
            return
        if self.path == "/api/saves/identifiers":
            return self.reply(200, json.dumps(list(range(len(FILES)))).encode())
        if found := re.fullmatch(r"/api/saves/(\d+)/content", self.path):
            with open(os.path.join(BASE, FILES[int(found[1])]), "rb") as file:
                return self.reply(200, file.read(), "application/octet-stream")
        self.reply(404, b"{}")

    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"]))
        if not self.allowed():
            return
        url = urllib.parse.urlparse(self.path)
        query = {k: v[0] for k, v in urllib.parse.parse_qs(url.query).items()}
        rom = next((f"{USER}/saves/{p}/{query['rom_id']}" for p in os.listdir(f"{BASE}/{USER}/saves") if os.path.isdir(f"{BASE}/{USER}/saves/{p}/{query['rom_id']}")), None)
        if url.path != "/api/saves" or rom is None:
            return self.reply(404, b"{}")
        message = email.parser.BytesParser(policy=email.policy.default).parsebytes(b"Content-Type: " + self.headers["Content-Type"].encode() + b"\r\n\r\n" + body)
        part = next(p for p in message.iter_parts() if p.get_param("name", header="content-disposition") == "saveFile")
        stem, ext = os.path.splitext(part.get_filename())
        name = f"{stem} [{datetime.datetime.now():%Y-%m-%d_%H-%M-%S-%f}"[:-3] + f"]{ext}"
        folder = os.path.join(rom, query["emulator"]) if "emulator" in query else rom
        os.makedirs(os.path.join(BASE, folder), exist_ok=True)
        with open(os.path.join(BASE, folder, name), "wb") as file:
            file.write(part.get_payload(decode=True))
        FILES.append(f"{folder}/{name}")
        self.reply(201, json.dumps({"id": len(FILES) - 1, "full_path": f"users/{folder}/{name}"}).encode())


http.server.ThreadingHTTPServer(("", PORT), Romm).serve_forever()
