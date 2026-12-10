"""Exercise PowerShell's real HTTP-error handling against a disposable loopback server."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import subprocess
import threading
import unittest

HELPER = Path(__file__).resolve().parents[1] / 'HrmIntegration.ps1'


class ProbeTransportTests(unittest.TestCase):
    def test_http_errors_and_redirects_do_not_forward_the_service_header(self):
        received = []

        class Handler(BaseHTTPRequestHandler):
            def do_POST(self):
                received.append((self.path, self.headers.get('X-GOS-HRM-Service')))
                self.rfile.read(int(self.headers.get('Content-Length', 0)))
                status = {'/denied': 401, '/invalid-date': 400, '/redirect': 302}.get(self.path, 500)
                self.send_response(status)
                if status == 302:
                    self.send_header('Location', '/must-not-follow')
                self.end_headers()

            def log_message(self, *_):
                pass

        server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            base = f'http://127.0.0.1:{server.server_port}'
            script = f"""
                $ErrorActionPreference='Stop'
                . '{HELPER.as_posix()}'
                foreach ($case in @(@('/denied',401),@('/invalid-date',400),@('/redirect',302))) {{
                    $result=Get-HrmHttpStatus ('{base}'+$case[0]) @{{'X-GOS-HRM-Service'='synthetic-only'}} '{{}}'
                    if($result.Status -ne $case[1]) {{ throw 'Unexpected HTTP status.' }}
                }}
                Write-Output 'Transport checks passed.'
            """
            result = subprocess.run(['pwsh', '-NoLogo', '-NoProfile', '-Command', script],
                                    text=True, capture_output=True, timeout=30)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(received, [('/denied', 'synthetic-only'),
                                        ('/invalid-date', 'synthetic-only'),
                                        ('/redirect', 'synthetic-only')])
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)


if __name__ == '__main__':
    unittest.main()
