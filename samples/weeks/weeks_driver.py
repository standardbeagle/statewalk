"""The sample's product, a week kept in a file, and three drivers for it: domain (all of it), page (one button) and inbox (only looks)."""
import json
import os
import sys
import tempfile

LEADS = {"team-lead", "owner", "cas"}


class Refused(Exception):
    pass


class Weeks:
    """The product. A session is who signed in."""

    def __init__(self, path):
        self.path = path

    def read(self):
        with open(self.path, encoding="utf-8") as f:
            return json.load(f)

    def write(self, week):
        with open(self.path + ".new", "w", encoding="utf-8") as f:
            json.dump(week, f)
        os.replace(self.path + ".new", self.path)

    def act(self, action, who):
        week = self.read()
        state = {"submit": "Open", "approve": "Submitted", "sendBack": "Submitted", "reopen": "Approved"}[action]
        if week["state"] != state:
            raise Refused({"submit": "not-open", "reopen": "not-approved"}.get(action, "not-submitted"))
        if action != "submit" and who not in LEADS:
            raise Refused("not-a-lead")
        if action in ("approve", "sendBack") and who == week["submitter"]:
            raise Refused("own-week")
        if action == "submit" and week["hours"] == 0:
            raise Refused("empty")
        if action == "submit":
            week.update(state="Submitted", submitter=who, notices=1)
        elif action == "approve":
            week.update(state="Approved", approver=who, notices=0)
        else:
            week.update(state="Open", submitter=None, approver=None, notices=0)
        self.write(week)


def main(kind):
    folder = tempfile.TemporaryDirectory(prefix="weeks-")
    store = os.path.join(folder.name, "week.json")
    players = {}

    def answer(r):
        op, given = r["op"], r.get("given", {})
        if op == "hello":
            return {"result": "ok", "driver": "weeks-" + kind}
        if op == "reset":
            # The row and the cast come with the reset, to every part.
            players.clear()
            players.update({a: r.get("cast", {}).get(a, a) for a in ("ann", "bob", "cas")})
            if kind != "domain":
                return {"result": "ok"}
            row = r.get("row", {})
            Weeks(store).write({"state": "Open", "hours": row.get("w1.hours", 40), "note": row.get("note"), "submitter": None, "approver": None, "notices": 0})
            return {"result": "ok", "gives": {"w1.store": store, "notice.store": store, **{a + ".session": p for a, p in players.items()}}}
        if op == "perform":
            try:
                Weeks(given.get("self.store", store)).act(r["action"], given["actor.session"])
            except Refused as no:
                return {"result": "refused", "code": str(no)}
            return {"result": "done"}
        if op == "observe":
            week = Weeks(given.get("self.store", store)).read()
            if r["machine"] == "Notice":
                return {"result": "ok", "fields": {"standing": week["notices"]}}
            actor = {p: a for a, p in players.items()}
            return {"result": "ok", "state": week["state"], "fields": {"hours": week["hours"], "submitter": actor.get(week["submitter"], "none"), "approver": actor.get(week["approver"], "none")}}
        return {"result": "ok"}

    with folder:
        for line in sys.stdin:
            r = json.loads(line)
            print(json.dumps({"id": r["id"], **answer(r)}), flush=True)
            if r["op"] == "bye":
                break


main(sys.argv[1])
