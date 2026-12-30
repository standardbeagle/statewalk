Feature: an item lost with its consumer
Scenario: a consumer dies before it acknowledges
  Do send on a as scheduler
  Do ask on c as scheduler
  Do deliver on c as scheduler with item=a1
  Do receive on c as scheduler
  Do dies on c as scheduler
