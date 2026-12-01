"""Minimal SSH server for testing SSHTunnel: password auth, direct-tcpip (-L/-D), tcpip-forward (-R).
Usage: fake_ssh_server.py <ssh_port> <control_port>   (connect to control_port to drop all SSH connections)"""
import socket, sys, threading, paramiko

SSH_PORT, CONTROL_PORT = int(sys.argv[1]), int(sys.argv[2])
HOST_KEY = paramiko.RSAKey.generate(2048)
transports = []

def relay(chan, sock):
    def pump(src_recv, dst_send):
        try:
            while True:
                data = src_recv(32768)
                if not data:
                    break
                dst_send(data)
        except Exception:
            pass
        finally:
            for c in (chan, sock):
                try: c.close()
                except Exception: pass
    threading.Thread(target=pump, args=(chan.recv, sock.sendall), daemon=True).start()
    threading.Thread(target=pump, args=(sock.recv, chan.sendall), daemon=True).start()

class Server(paramiko.ServerInterface):
    def __init__(self, t):
        self.t, self.pending, self.listeners = t, {}, {}
    def get_allowed_auths(self, username): return "password"
    def check_auth_password(self, u, p):
        return paramiko.AUTH_SUCCESSFUL if (u, p) == ("tester", "test-password") else paramiko.AUTH_FAILED
    def check_channel_request(self, kind, chanid):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED
    def check_channel_direct_tcpip_request(self, chanid, origin, destination):
        self.pending[chanid] = destination
        return paramiko.OPEN_SUCCEEDED
    def check_port_forward_request(self, address, port):
        ls = socket.socket(); ls.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        ls.bind(("127.0.0.1", port)); ls.listen(5)
        self.listeners[port] = ls
        def loop():
            while True:
                try: s, peer = ls.accept()
                except OSError: return
                try:
                    ch = self.t.open_forwarded_tcpip_channel(peer, (address, port))
                    relay(ch, s)
                except Exception as e:
                    print("forward open failed", e, flush=True); s.close()
        threading.Thread(target=loop, daemon=True).start()
        print(f"-R listening on {port}", flush=True)
        return port
    def cancel_port_forward_request(self, address, port):
        ls = self.listeners.pop(port, None)
        if ls: ls.close()

def handle(client):
    t = paramiko.Transport(client); t.add_server_key(HOST_KEY)
    srv = Server(t); t.start_server(server=srv); transports.append((t, srv))
    while t.is_active():
        ch = t.accept(1)
        if ch is None: continue
        dest = srv.pending.pop(ch.get_id(), None)
        if dest is None: continue
        try:
            relay(ch, socket.create_connection(dest, timeout=5))
        except Exception as e:
            print("direct-tcpip connect failed", dest, e, flush=True); ch.close()
    for ls in srv.listeners.values(): ls.close()

def control():
    cs = socket.socket(); cs.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    cs.bind(("127.0.0.1", CONTROL_PORT)); cs.listen(5)
    while True:
        c, _ = cs.accept(); c.close()
        for t, srv in list(transports):
            for ls in srv.listeners.values(): ls.close()
            t.close()
        transports.clear(); print("dropped all connections", flush=True)

threading.Thread(target=control, daemon=True).start()
ss = socket.socket(); ss.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
ss.bind(("127.0.0.1", SSH_PORT)); ss.listen(10)
print(f"fake ssh server on {SSH_PORT}", flush=True)
while True:
    c, _ = ss.accept()
    threading.Thread(target=handle, args=(c,), daemon=True).start()
