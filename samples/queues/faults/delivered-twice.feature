Feature: an item delivered twice
# c has a1 and has not acknowledged it. The queue takes it for undelivered and gives it to d as well.
Scenario: two consumers acknowledge one item
  Do send on a as scheduler
  Do ask on c as scheduler
  Do ask on d as scheduler
  Do deliver on c as scheduler with item=a1
  Do receive on c as scheduler
  Do deliverAgain on d as scheduler with item=a1
  Do receive on d as scheduler
  Do acknowledge on c as scheduler
  Do acknowledge on d as scheduler
