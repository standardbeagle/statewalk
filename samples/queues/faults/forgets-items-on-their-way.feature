Feature: a wrong rule, on the right queue
# Nothing is wrong here but the rule "produced = queued + consumed": a1 is neither, it is on its way.
Scenario: an item is on its way
  Do send on a as scheduler
  Do ask on c as scheduler
  Do deliver on c as scheduler with item=a1
