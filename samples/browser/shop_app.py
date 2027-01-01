"""The shop: a server that takes orders, and its page. Each fault is one the model without browser steps does not see."""
from wire import Refused

FAULTS = ("double", "back", "draft", "tab")


class Server:
    def __init__(self, fault):
        self.fault = fault
        self.orders = []
        self.taken = set()  # the carts that are sold, or being sold

    def place(self, cart, address):
        """One request. Where it yields it waits for the payment, and another may come in."""
        if cart in self.taken:
            return
        if self.fault != "double":
            self.taken.add(cart)
        yield
        self.orders.append((cart, address))
        self.taken.add(cart)
        if self.fault == "back":
            self.taken.discard(cart)  # forgets what was sold


class Page:
    def __init__(self, server, browser, tab):
        self.server, self.browser = server, browser
        self.cart_in = tab.session if server.fault == "tab" else browser.storage
        # What was ordered is the server's to say; before that only the browser has the address.
        self.address = dict(server.orders).get(self.cart) or browser.storage.get(f"address of {self.cart}", "none")

    @property
    def cart(self):
        return self.cart_in.get("cart")

    @property
    def state(self):
        if self.cart in dict(self.server.orders):
            return "Ordered"
        return "Empty" if self.cart is None else "InCart" if self.address == "none" else "Addressed"

    def add(self):
        if self.cart is not None:
            raise Refused("the cart is full")
        self.cart_in["cart"] = "cart-1"

    def type_address(self, street):
        if self.state not in ("InCart", "Addressed"):
            raise Refused("there is no address to type here")
        self.address = street
        if self.server.fault != "draft":
            self.browser.storage[f"address of {self.cart}"] = street

    def press_place(self):
        """The form as it stands on the screen, which may be one the buyer came back to."""
        return self.server.place(self.cart, self.address)
