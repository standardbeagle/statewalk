"""The protocol with statewalk: one JSON line for each request and answer (docs/cli.md, "Driver protocol")."""
import json
import sys


class Refused(Exception):
    """The page offers no such control now."""


def serve(name, start):
    """`start()` makes the app as a scenario finds it. It has `perform(action, args)` and `observe()`."""
    app = None
    for line in sys.stdin:
        request = json.loads(line)
        answer = {"result": "ok"}
        if request["op"] == "hello":
            answer["driver"] = name
        elif request["op"] == "reset":
            app = start()
        elif request["op"] == "perform":
            try:
                app.perform(request["action"], request.get("args") or {})
                answer = {"result": "done"}
            except Refused as why:
                answer = {"result": "refused", "message": str(why)}
        elif request["op"] == "observe":
            answer.update(app.observe())
        print(json.dumps({"id": request["id"], **answer}), flush=True)
        if request["op"] == "bye":
            break
