"""A tiny blog, the product of this sample. It has one fault."""


class Refused(Exception):
    pass


class Blog:
    def __init__(self):
        self.status = "draft"

    def publish(self):
        if self.status == "published":
            raise Refused("already published")
        self.status = "published"

    def unpublish(self):
        if self.status != "published":
            raise Refused("not published")
        self.status = "draft"

    def delete(self):
        if self.status == "deleted":
            raise Refused("already deleted")
        self.status = "deleted"
