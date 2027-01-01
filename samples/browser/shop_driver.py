"""Drives the shop in the stand-in for a browser. An argument puts one of its faults in: double, back, draft or tab."""
import sys

import browser as browsers
from shop_app import FAULTS, Page, Server
from wire import Refused, serve


class Shop:
    def __init__(self, fault):
        self.server = Server(fault)
        self.browser = browsers.Browser(lambda browser, tab, address: Page(self.server, browser, tab), "/")

    def perform(self, action, args):
        page = self.browser.page
        if browsers.perform(self.browser, action):
            return
        if action == "add":
            page.add()
        elif action == "address":
            page.type_address(args["street"])
        elif action == "place-again-after-back":
            self.browser.travel(-1, kept=True)
            self.send(lambda: [*self.browser.page.press_place()])
        elif page.state != "Addressed":
            raise Refused("there is nothing to place")
        elif action == "place":
            self.send(lambda: [*page.press_place()])
        elif action == "place-twice":
            self.send(lambda: browsers.twice(page.press_place))

    def send(self, press):
        press()
        self.browser.go("/thanks")

    def observe(self):
        page = self.browser.page
        return {"state": page.state, "fields": {"address": page.address, "orders": len(self.server.orders)}}


fault = sys.argv[1] if len(sys.argv) > 1 else None
if fault not in (None, *FAULTS):
    sys.exit(f"no fault '{fault}' (expected {', '.join(FAULTS)})")
serve("shop", lambda: Shop(fault))
