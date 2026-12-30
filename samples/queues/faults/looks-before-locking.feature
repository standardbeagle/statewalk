Feature: looking for room before taking the lock
# One item is in the line. b saw room before it was there, and a sees room for its second: both write.
Scenario: three items in a queue for two
  Do look on a as scheduler
  Do lock on a as scheduler
  Do look on b as scheduler
  Do write on a as scheduler
  Do release on a as scheduler
  Do lock on b as scheduler
  Do wake on a as scheduler
  Do look on a as scheduler
  Do write on b as scheduler
  Do release on b as scheduler
  Do lock on a as scheduler
  Do write on a as scheduler
