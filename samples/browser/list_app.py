"""A list whose page has its filter and its position in the address, where a reload and the history find them again."""
from urllib.parse import parse_qs, urlencode, urlsplit

from wire import Refused

FAULTS = ("filter", "position")
LAST = 3


class Page:
    def __init__(self, fault, browser, address):
        self.fault, self.browser = fault, browser
        url = urlsplit(address)
        query = {k: v[0] for k, v in parse_qs(url.query).items()}
        self.state = "Open" if url.path == "/entry" else "Shown"
        self.filter = query.get("filter", "all")
        self.position = int(query.get("position", 1))

    def address(self, path="/"):
        where = {"filter": self.filter, "position": self.position}
        where.pop(self.fault, None)  # a faulty list forgets it
        return f"{path}?{urlencode(where)}"

    def set(self, **where):
        self.__dict__.update(where)
        self.browser.replace(self.address())

    def filter_by(self, what):
        self.on("Shown")
        self.set(filter=what, position=1)

    def next(self):
        self.on("Shown")
        if self.position == LAST:
            raise Refused("this is the last entry")
        self.set(position=self.position + 1)

    def on(self, state):
        if self.state != state:
            raise Refused(f"not on a page that is {state}")
