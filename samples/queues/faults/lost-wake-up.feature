Feature: a lost wake-up
# c found nothing. It has let go of the lock and is not among the sleepers yet when a wakes them.
Scenario: a consumer sleeps beside an item
  Do lock on c as scheduler
  Do look on c as scheduler
  Do sleep on c as scheduler
  Do lock on a as scheduler
  Do look on a as scheduler
  Do write on a as scheduler
  Do release on a as scheduler
  Do wake on a as scheduler
  Do join on c as scheduler
