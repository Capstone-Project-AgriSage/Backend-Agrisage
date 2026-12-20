"""Disposable Local REST fixture for delivery-proofs. No credentials or files on disk."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Lock
import re

objects = {}
mutex = Lock()
prefix = "/storage/v1/object/"
path = re.compile(r"delivery-proofs/[0-9]{4}/[0-9]{2}/[a-f0-9]{32}\.(?:jpg|jpeg|png|webp)")


class Proof(BaseHTTPRequestHandler):
    def reply(self, status, data=b"{}", mime="application/json"):
        self.send_response(status)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, fmt, *args):
        pass

    def do_POST(self):
        key = self.path.removeprefix(prefix)
        if self.headers.get("apikey") != "local-fixture-only" or not path.fullmatch(key):
            return self.reply(403)
        size = int(self.headers.get("Content-Length", "0"))
        if not 0 < size <= 5242880:
            return self.reply(413)
        data = self.rfile.read(size)
        if len(data) != size:
            return self.reply(400)
        with mutex:
            if key in objects:
                return self.reply(409)
            if len(objects) >= 64:
                return self.reply(503)
            objects[key] = (data, self.headers["Content-Type"])
        self.reply(200)

    def do_GET(self):
        if self.path == "/count":
            return self.reply(200, str(len(objects)).encode())
        if not self.path.startswith(prefix + "public/"):
            return self.reply(404)
        found = objects.get(self.path.removeprefix(prefix + "public/"))
        self.reply(200, *found) if found else self.reply(404)

    def do_DELETE(self):
        if self.headers.get("apikey") != "local-fixture-only":
            return self.reply(403)
        with mutex:
            removed = objects.pop(self.path.removeprefix(prefix), None)
        self.reply(200 if removed else 404)


if __name__ == "__main__":
    ThreadingHTTPServer(("127.0.0.1", 55997), Proof).serve_forever()
