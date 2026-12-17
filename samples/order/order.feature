Feature: a purchase order

Scenario: a manager approves a submitted order
  Given o1 is Submitted
  Do approve on o1 as max
  Expect o1 is Approved

Scenario: a customer cannot approve their own order
  Navigate o1 to Submitted as cara
  Do approve on o1 as cara
  Expect refused
  Expect o1 is Submitted

Scenario: a rejected order is revised and cancelled
  Navigate o1 to Rejected
  Do revise on o1 as cara
  Do cancel on o1 as cara
  Expect o1 is Cancelled
  Do submit on o1 as cara
  Expect refused
