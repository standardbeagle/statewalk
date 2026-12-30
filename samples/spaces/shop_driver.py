"""The sample's product, a small shop, and the driver for it. An argument puts one of FAULTS back: python3 shop_driver.py cancel-twice."""
import json
import sys

FAULTS = {
    "oversell": "an order does not look at the shelf",
    "one-too-many": "the last piece is promised once more",
    "last-piece-kept": "the last piece is never sold",
    "back-does-not-count": "what came back is not sold again",
    "cancel-keeps": "a cancelled order puts nothing back",
    "paid-cancel-keeps": "an order that was paid puts nothing back when it is cancelled",
    "cancel-twice": "cancelling twice puts the pieces back twice",
    "cancel-shipped": "an order that has left can be cancelled",
    "pay-cancelled": "paying brings a cancelled order back",
    "ship-unpacked": "an order can leave unpacked",
    "return-unshipped": "a return does not look at its order",
    "receive-twice": "one return can be received twice",
}


class Refused(Exception):
    pass


class Shop:
    """The product: a shelf that counts what went out and what came back, orders by number, and returns by order."""

    def __init__(self, stock, fault=None):
        self.stock, self.out, self.back = stock, 0, 0
        self.orders, self.returns = {}, {}
        self.fault = fault

    def _take(self, units):
        back = 0 if self.fault == "back-does-not-count" else self.back
        free = self.stock + back - self.out + {"one-too-many": 1, "last-piece-kept": -1}.get(self.fault, 0)
        if units > free and self.fault != "oversell":
            raise Refused("sold-out")
        self.out += units

    def place(self, number, units):
        self._take(units)
        self.orders[number] = {"state": "Placed", "units": units}

    def _move(self, number, to, *allowed):
        order = self.orders[number]
        if order["state"] not in allowed:
            raise Refused("not-now")
        before, order["state"] = order["state"], to
        return before

    def pay(self, number):
        self._move(number, "Paid", "Placed", *(["Cancelled"] if self.fault == "pay-cancelled" else []))

    def pack(self, number):
        self._move(number, "Packed", "Paid")

    def unpack(self, number):
        self._move(number, "Paid", "Packed")

    def ship(self, number):
        # A shop without a packing table ships what is placed.
        self._move(number, "Shipped", "Packed", *(["Paid"] if self.fault == "ship-unpacked" else []))

    def cancel(self, number):
        more = {"cancel-twice": ["Cancelled"], "cancel-shipped": ["Shipped"]}.get(self.fault, [])
        before = self._move(number, "Cancelled", "Placed", "Paid", *more)
        if self.fault != "cancel-keeps" and not (self.fault == "paid-cancel-keeps" and before == "Paid"):
            self.back += self.orders[number]["units"]

    def ask(self, number):
        if self.orders.get(number, {}).get("state") != "Shipped" and self.fault != "return-unshipped":
            raise Refused("not-shipped")
        self.returns[number] = "Asked"

    def receive(self, number):
        if self.returns[number] != "Asked" and not (self.fault == "receive-twice" and self.returns[number] == "Received"):
            raise Refused("not-asked")
        self.returns[number] = "Received"
        self.back += self.orders.get(number, {"units": 1})["units"]

    def turn_down(self, number):
        if self.returns[number] != "Asked":
            raise Refused("not-asked")
        self.returns[number] = "TurnedDown"


CUSTOMER = {"place", "pay", "cancel", "ask"}


def start(fixture, fault):
    if fixture == "two-shipped":
        shop = Shop(3)
        for number, units in (("1", 1), ("2", 2)):
            shop.place(number, units)
            shop.pay(number)
            shop.pack(number)
            shop.ship(number)
        shop.fault = fault
        return shop
    return Shop(int(fixture.split("-")[1]), fault)


def main(fault):
    shop, model = None, ""

    def perform(r):
        action, number = r["action"], r["instance"][1:]
        if (r["actor"] == "ann") != (action in CUSTOMER):
            raise Refused("not-yours")
        if action == "place":
            shop.place(number, int(r["args"]["units"]))
        elif action == "ship" and model == "shelf":
            # There the model has no payment and no packing: they belong to its one step.
            if shop.orders[number]["state"] == "Placed":
                shop.pay(number)
                shop.pack(number)
            shop.ship(number)
        else:
            getattr(shop, action.replace("-", "_"))(number)

    def observe(r):
        if r["machine"] == "Shelf":
            return {"state": "Open", "fields": {"stock": shop.stock, "out": shop.out, "back": shop.back}}
        number = r["instance"][1:]
        if r["machine"] == "Order":
            order = shop.orders.get(number)
            return {"state": order["state"], "fields": {"units": order["units"]}} if order else {"state": "None"}
        return {"state": shop.returns.get(number, "None"), "fields": {"of": "o" + number}}

    for line in sys.stdin:
        r = json.loads(line)
        reply = {"result": "ok"}
        if r["op"] == "hello":
            model, reply["driver"] = r["model"], "shop"
        elif r["op"] == "reset":
            shop = start(r["fixture"], fault)
        elif r["op"] == "perform":
            try:
                perform(r)
                reply = {"result": "done"}
            except Refused as no:
                reply = {"result": "refused", "code": str(no)}
        elif r["op"] == "observe":
            reply.update(observe(r))
        print(json.dumps({"id": r["id"], **reply}), flush=True)
        if r["op"] == "bye":
            break


if len(sys.argv) > 1 and sys.argv[1] not in FAULTS:
    sys.exit(f"no fault '{sys.argv[1]}': {', '.join(FAULTS)}")
main(sys.argv[1] if len(sys.argv) > 1 else None)
