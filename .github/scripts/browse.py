# Checks that an independent mDNS client can find the server.
import sys, time
from zeroconf import ServiceBrowser, Zeroconf

found = {}

class Listener:
    def add_service(self, zc, kind, name):
        info = zc.get_service_info(kind, name, 3000)
        if info and info.properties.get(b"name") == b"DevHost":
            found[name] = (info.parsed_addresses(), info.port)
    update_service = add_service
    def remove_service(self, *_):
        pass

zc = Zeroconf()
ServiceBrowser(zc, "_remotelock._tcp.local.", Listener())
for _ in range(20):
    if found:
        break
    time.sleep(1)
zc.close()
print(f"::notice title=mDNS::{found}")
sys.exit(0 if found else 1)
