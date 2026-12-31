"""The driver: it does what statewalk asks for on the real code, and says what state that code is in."""
import json
import sys

from blog import Blog, Refused

blog = Blog()


def answer(request):
    global blog
    op = request["op"]
    if op == "hello":
        return {"result": "ok", "driver": "post"}
    if op == "reset":
        blog = Blog()
    if op == "perform":
        try:
            getattr(blog, request["action"])()
        except Refused as reason:
            return {"result": "refused", "message": str(reason)}
        return {"result": "done"}
    if op == "observe":
        return {"result": "ok", "state": blog.status.capitalize()}
    return {"result": "ok"}


for line in sys.stdin:
    request = json.loads(line)
    print(json.dumps({"id": request["id"], **answer(request)}), flush=True)
    if request["op"] == "bye":
        break
