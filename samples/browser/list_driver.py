"""Drives the list in the stand-in for a browser. An argument makes it forget something: filter or position."""
import sys

import browser as browsers
from list_app import FAULTS, Page
from wire import serve


class List:
    def __init__(self, fault):
        self.browser = browsers.Browser(lambda browser, tab, address: Page(fault, browser, address), "/")

    def perform(self, action, args):
        page = self.browser.page
        if browsers.perform(self.browser, action):
            return
        if action == "filter":
            page.filter_by(args["by"])
        elif action == "next":
            page.next()
        elif action == "open":
            page.on("Shown")
            self.browser.go(page.address("/entry"))
        elif action == "close":
            page.on("Open")
            self.browser.travel(-1, kept=True)

    def observe(self):
        page = self.browser.page
        # An entry has no list on its page; what the list shows is seen when it is back.
        return {"state": page.state, "fields": {"filter": page.filter, "position": page.position} if page.state == "Shown" else {}}


fault = sys.argv[1] if len(sys.argv) > 1 else None
if fault not in (None, *FAULTS):
    sys.exit(f"no fault '{fault}' (expected {', '.join(FAULTS)})")
serve("list", lambda: List(fault))
