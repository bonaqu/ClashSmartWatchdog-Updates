#!/usr/bin/env python3
"""CI-only Mihomo fixture. NEVER run as a replacement for the real VPN core.

The DNS endpoint intentionally returns 500 to verify that an upstream DNS failure
stays visible as a WARN without defeating the mandatory controller/install gate.
"""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import socket
import struct
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote, urlsplit

HOST = '127.0.0.1'
API_PORT = 9097
PROBE_PORT = 17897
SILENT_API = Path(__file__).with_name('.watchdog_mock_silent')
SILENT_HITS = Path(__file__).with_name('.watchdog_mock_silent_hits')
OUTAGE_FILE = Path(__file__).with_name('.watchdog_mock_outage')
OUTAGE_HITS = Path(__file__).with_name('.watchdog_mock_outage_hits')
WS_BURST = Path(__file__).with_name('.watchdog_mock_ws_burst')
WS_HITS = Path(__file__).with_name('.watchdog_mock_ws_hits')
FAILOVER_ACTIVE = Path(__file__).with_name('.watchdog_mock_failover_active')
FAILOVER_DOWN = Path(__file__).with_name('.watchdog_mock_failover_down')
FAILOVER_SELECTED = Path(__file__).with_name('.watchdog_mock_failover_selected')
FAILOVER_SWITCHES = Path(__file__).with_name('.watchdog_mock_failover_switches')
FAILOVER_PROBES = Path(__file__).with_name('.watchdog_mock_failover_probes')
FAILOVER_IGNORE_PUT = Path(__file__).with_name('.watchdog_mock_failover_ignore_put')
FAILOVER_GROUP = 'Relay-VLESS-Xray-Smart'
FAILOVER_ROOT = 'Relay-сервера'
FAILOVER_NODES = ['CI fast A', 'CI stable B', 'CI slow C']
FAILOVER_LOCK = threading.Lock()
TRAFFIC_STALL = Path(__file__).with_name('.watchdog_mock_traffic_stall')
TRAFFIC_STALL_HITS = Path(__file__).with_name('.watchdog_mock_traffic_stall_hits')


class ApiHandler(BaseHTTPRequestHandler):
    def log_message(self, _format, *_args):
        pass

    def do_GET(self):
        path = unquote(urlsplit(self.path).path)
        # Test-only fault injection. Not enabled unless isolated CI creates a marker.
        if SILENT_API.exists():
            with SILENT_HITS.open('a', encoding='utf-8') as hits:
                hits.write(path + '\n')
            if path == '/version':
                time.sleep(8)
                return
            return self.json_response({'error': 'Unexpected dependent API call'}, status=503)
        if OUTAGE_FILE.exists() and path != '/dns/query':
            try:
                with OUTAGE_HITS.open('a', encoding='utf-8') as hits:
                    hits.write(path + '\n')
            except OSError:
                pass
            return self.json_response({'error': 'CI simulated controller outage'}, status=503)
        if path == '/logs' and WS_BURST.exists() and self.headers.get('Upgrade', '').lower() == 'websocket':
            return self.websocket_log_burst()
        if path == '/traffic' and TRAFFIC_STALL.exists() and self.headers.get('Upgrade', '').lower() == 'websocket':
            return self.websocket_traffic_stall()
        # The failover test is opt-in; normal self-tests keep their mock API.
        if FAILOVER_ACTIVE.exists():
            if path == '/proxies/CI-Root-Selector':
                return self.json_response({'now': 'CI-Alternate-Smart', 'all': ['CI-Alternate-Smart']})
            if path == '/proxies/' + FAILOVER_ROOT:
                return self.json_response({'now': FAILOVER_GROUP, 'all': [FAILOVER_GROUP]})
            if path == '/proxies/' + FAILOVER_GROUP:
                with FAILOVER_LOCK:
                    selected = FAILOVER_SELECTED.read_text(encoding='utf-8').strip() if FAILOVER_SELECTED.exists() else FAILOVER_NODES[0]
                return self.json_response({'now': selected, 'all': FAILOVER_NODES})
            if path == '/providers/proxies':
                return self.json_response({'providers': {'CI provider': {'proxies': [{'name': 'CI slow C'}]}}})
            if path == '/providers/proxies/CI provider/CI slow C/healthcheck':
                with FAILOVER_LOCK, FAILOVER_PROBES.open('a', encoding='utf-8') as probes:
                    probes.write('CI slow C (provider)\n')
                return self.json_response({'delay': 110})
            if path.startswith('/proxies/') and path.endswith('/delay'):
                node = path[len('/proxies/'):-len('/delay')]
                delays = {'CI fast A': 30, 'CI stable B': 55}
                if node not in delays:
                    return self.json_response({'message': 'not found'}, status=404)
                with FAILOVER_LOCK, FAILOVER_PROBES.open('a', encoding='utf-8') as probes:
                    probes.write(node + '\n')
                if node == 'CI fast A' and FAILOVER_DOWN.exists():
                    return self.json_response({'message': 'simulated failed proxy'}, status=504)
                return self.json_response({'delay': delays[node]})
        if path == '/version':
            return self.json_response({'version': 'ci-mihomo-mock-1'})
        if path.startswith('/proxies/'):
            return self.json_response({'now': 'VLESS CI node', 'all': ['VLESS CI node']})
        if path == '/rules':
            return self.json_response({'rules': [
                {'type': 'DOMAIN', 'proxy': 'Gemini', 'payload': 'gemini.google.com'},
                {'type': 'DOMAIN', 'proxy': 'Torrent', 'payload': 'torrent.example'},
                {'type': 'MATCH', 'proxy': 'Все остальное', 'payload': ''},
            ]})
        if path == '/providers/proxies':
            return self.json_response({'providers': {'CI provider': {}}})
        if path == '/dns/query':
            return self.json_response({'error': 'simulated DNS upstream error'}, status=500)
        return self.json_response({'error': 'unknown CI endpoint ' + path}, status=404)

    def do_PUT(self):
        path = unquote(urlsplit(self.path).path)
        if not FAILOVER_ACTIVE.exists() or path != '/proxies/' + FAILOVER_GROUP:
            return self.json_response({'error': 'mock PUT unsupported'}, status=404)
        try:
            length = int(self.headers.get('Content-Length', '0'))
            if length <= 0 or length > 8192:
                return self.json_response({'error': 'body too large'}, status=400)
            node = json.loads(self.rfile.read(length)).get('name')
            if node not in FAILOVER_NODES:
                return self.json_response({'error': 'unknown candidate'}, status=400)
            with FAILOVER_LOCK:
                before = FAILOVER_SELECTED.read_text(encoding='utf-8').strip() if FAILOVER_SELECTED.exists() else FAILOVER_NODES[0]
                ignored = FAILOVER_IGNORE_PUT.exists()
                if not ignored:
                    FAILOVER_SELECTED.write_text(node, encoding='utf-8')
                with FAILOVER_SWITCHES.open('a', encoding='utf-8') as f:
                    f.write(f'{before}->{node}' + (' (ignored)' if ignored else '') + '\n')
            # Deliberately return HTTP 200 even when the fixture ignores PUT:
            # Watchdog MUST verify a separate GET, not trust transport success.
            return self.json_response({'ok': True})
        except (OSError, ValueError):
            return self.json_response({'error': 'invalid PUT'}, status=400)

    def websocket_traffic_stall(self):
        """Valid /traffic sample followed by an idle OPEN socket for 23s.

        This models a controller/network freeze where TCP is not closed,
        unlike connection-refused or WebSocket CLOSE responses.
        """
        key = self.headers.get('Sec-WebSocket-Key', '')
        if not key:
            return self.json_response({'error': 'missing websocket key'}, status=400)
        accept = base64.b64encode(hashlib.sha1(
            (key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').encode('ascii')
        ).digest()).decode('ascii')
        self.protocol_version = 'HTTP/1.1'
        self.send_response(101, 'Switching Protocols')
        self.send_header('Upgrade', 'websocket')
        self.send_header('Connection', 'Upgrade')
        self.send_header('Sec-WebSocket-Accept', accept)
        self.end_headers()
        try:
            raw = json.dumps({'up': 1000000, 'down': 2000000}).encode('utf-8')
            frame = bytes([0x81, len(raw)]) + raw
            self.connection.sendall(frame)
            with TRAFFIC_STALL_HITS.open('a', encoding='utf-8') as marker:
                marker.write('sample sent then blocked\n')
            time.sleep(23)
        except (OSError, ConnectionError):
            pass
        finally:
            self.close_connection = True

    def websocket_log_burst(self):
        """CI-only RFC6455 handshake and bounded set of unmasked server frames.

        Sends malformed-looking log *content*, not malformed wire framing.
        The running Watchdog must persist exactly one sanitized line per event.
        """
        key = self.headers.get('Sec-WebSocket-Key', '')
        if not key:
            return self.json_response({'error': 'missing websocket key'}, status=400)
        accept = base64.b64encode(hashlib.sha1(
            (key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').encode('ascii')
        ).digest()).decode('ascii')
        self.protocol_version = 'HTTP/1.1'
        self.send_response(101, 'Switching Protocols')
        self.send_header('Upgrade', 'websocket')
        self.send_header('Connection', 'Upgrade')
        self.send_header('Sec-WebSocket-Accept', accept)
        self.end_headers()
        try:
            for n in range(8):
                payload = json.dumps({
                    'level': 'warning',
                    'message': f'WS-BURST-{n}\r\nFORGED-DISK-EVENT\n' + 'Z' * 12000
                }).encode('utf-8')
                # Valid single-frame text, no client masking (RFC6455 server).
                if len(payload) < 65536:
                    frame = b'\x81\x7e' + struct.pack('!H', len(payload)) + payload
                else:
                    frame = b'\x81\x7f' + struct.pack('!Q', len(payload)) + payload
                self.connection.sendall(frame)
            self.connection.sendall(b'\x88\x00')
            with WS_HITS.open('a', encoding='utf-8') as out:
                out.write('8\n')
        except (OSError, ConnectionError):
            pass
        finally:
            self.close_connection = True

    def json_response(self, payload, status=200):
        raw = json.dumps(payload).encode('utf-8')
        self.send_response(status)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)


def probe_loop(listener):
    while True:
        conn, _ = listener.accept()
        conn.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--api-port', type=int, default=API_PORT)
    parser.add_argument('--probe-port', type=int, default=PROBE_PORT)
    parser.add_argument('--ready-file', type=Path)
    args = parser.parse_args()
    probe = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    # Windows SO_REUSEADDR can attach to another process's listener. A local
    # fixture must fail closed if a user already owns either requested port.
    if hasattr(socket, 'SO_EXCLUSIVEADDRUSE'):
        probe.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
    probe.bind((HOST, args.probe_port))
    probe.listen(8)
    threading.Thread(target=probe_loop, args=(probe,), daemon=True).start()
    class ExclusiveServer(ThreadingHTTPServer):
        allow_reuse_address = False

        def server_bind(self):
            if hasattr(socket, 'SO_EXCLUSIVEADDRUSE'):
                self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            super().server_bind()

    with ExclusiveServer((HOST, args.api_port), ApiHandler) as server:
        if args.ready_file:
            args.ready_file.write_text(json.dumps({
                'apiPort': server.server_port, 'probePort': probe.getsockname()[1]
            }), encoding='utf-8')
        print('CI Mihomo mock ready on localhost only', flush=True)
        server.serve_forever()


if __name__ == '__main__':
    main()
