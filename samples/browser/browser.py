"""A stand-in for a browser: tabs with a history, what a page keeps in them, and time. A real driver has a real one (Playwright, agnt)."""


class Tab:
    def __init__(self):
        self.session = {}  # sessionStorage: this tab's alone
        self.history = []  # the address and the page of each entry
        self.at = -1

    @property
    def page(self):
        return self.history[self.at][1]


class Browser:
    """`show(browser, tab, address)` makes the page an address shows, from nothing but what is stored and what the server says."""

    def __init__(self, show, address):
        self.show = show
        self.storage = {}  # localStorage: every tab's
        self.pending = []  # what a page does after a while
        self.tab = Tab()
        self.go(address)

    @property
    def page(self):
        return self.tab.page

    @property
    def address(self):
        return self.tab.history[self.tab.at][0]

    def go(self, address):
        del self.tab.history[self.tab.at + 1:]
        self.tab.history.append((address, self.show(self, self.tab, address)))
        self.tab.at += 1

    def replace(self, address):
        """history.replaceState: another address for the same page."""
        self.tab.history[self.tab.at] = (address, self.page)

    def travel(self, by, kept):
        """Back and forward. A browser may have `kept` the page as it was left, or may make it again."""
        self.tab.at += by
        if not kept:
            self.reload()

    def reload(self):
        self.tab.history[self.tab.at] = (self.address, self.show(self, self.tab, self.address))

    def second_tab(self):
        address, self.tab = self.address, Tab()
        self.go(address)

    def idle(self):
        while self.pending:
            self.pending.pop(0)()


def perform(browser, step):
    """The browser steps of a state (docs/design/browser-steps.md); False when it is none of them."""
    if step == "reload":
        browser.reload()
    elif step == "back":
        browser.go("/elsewhere")
        browser.travel(-1, kept=False)
    elif step == "forward":
        # A page to go back to: the address is opened once more, as it would be from a bookmark.
        browser.go("/elsewhere")
        browser.travel(-1, kept=False)
        browser.travel(+1, kept=False)
        browser.travel(-1, kept=False)
    elif step == "second-tab":
        browser.second_tab()
    elif step == "idle":
        browser.idle()
    elif step == "click-away":
        getattr(browser.page, "click_away", lambda: None)()
    else:
        return False
    return True


def twice(press):
    """Presses twice, the second time before the first is answered: each request goes as far as it gets before the other is done."""
    requests = [press(), press()]
    while requests:
        requests = [r for r in requests if next(r, "done") != "done"]
