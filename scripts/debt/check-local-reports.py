"""Compare a single-store local QA snapshot with its matching reports and inventory workbook.

Usage: python check-local-reports.py PATH/TO/PREFIX PATH/TO/reconcile.csv
Use PREFIX-dashboard.json, PREFIX-summary.json, PREFIX-debt-aging.json etc.
Include PREFIX-financial.json and PREFIX-{inventory-movement,debt,revenue}.xlsx.
Take all reports on the same business date with a period covering the fixture's entire history.
"""
import csv
import json
import sys
from decimal import Decimal
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile


def check(prefix, reconciliation):
    def report(name):
        return json.loads(Path(f"{prefix}-{name}.json").read_text("utf-8-sig"), parse_float=Decimal)

    def equal(name, *values):
        if len(set(values)) != 1:
            raise ValueError(f"{name}: {values}")
        print(name, values[0])

    entries, anomalies = Path(reconciliation).read_text("utf-8-sig").split("check_name,violations")
    accounts = list(csv.DictReader(entries.splitlines()))
    if not accounts:
        raise ValueError("Empty fixture")
    for name, count in csv.reader(anomalies.strip().splitlines()):
        equal(name, int(count), 0)
    for row in accounts:
        for field in ("entry_gap", "ledger_gap", "payment_gap", "interest_gap", "invalid_entries",
                      "legacy_interest", "review_reversals"):
            equal(field, Decimal(row[field]), 0)

    def total(key):
        return sum(Decimal(row[key]) for row in accounts)

    summary = report("summary")
    dashboard = report("dashboard")
    credit = report("credit-exposure")["totals"]
    aging = report("debt-aging")["totals"]
    collections = report("debt-collections")
    equal("balance", total("current_balance"), summary["outstandingAmount"], dashboard["totalOutstandingDebt"],
          credit["outstanding"], aging["total"], total("principal_due") + total("interest_due"))
    equal("overdue", dashboard["totalOverdueDebt"], aging["total"] - aging["notDue"], summary["overdueAmount"])
    equal("principal", total("principal_due"), summary["principalOutstanding"])
    equal("interest", total("earned"), summary["interestAmount"])
    equal("late", total("late_earned"), summary["overdueInterestAmount"])
    equal("interest_due", total("interest_due"), summary["interestOutstanding"] + summary["overdueInterestOutstanding"],
          total("earned") + total("late_earned") - total("interest_paid") - total("interest_reduced"))
    equal("paid", total("received"), summary["totalPaid"], collections["totals"]["collectedAmount"])
    equal("held", total("held"), credit["reservedCredit"])
    equal("available", total("raw_available"), credit["availableCredit"])
    seasons = report("debt-by-season")["items"]
    print("outside_origin_seasons", total("current_balance") - sum(x["origin"]["outstandingAmount"] for x in seasons))
    print("outside_collection_seasons", total("current_balance") - sum(x["collection"]["toCollectAmount"] for x in seasons))
    sales = report("sales")
    inventory = report("inventory-movement")
    revenue = report("revenue-summary")
    for key in ("fromDate", "toDate"):
        equal(key, sales[key], revenue[key], collections[key], inventory[key])
    for key in ("netSales", "returnValue", "fulfilledValue", "costOfGoods", "grossProfit", "orderCount"):
        equal(key, sales["totals"][key], revenue["current"][key])
    equal("sales_value", sales["totals"]["netSales"], sales["totals"]["fulfilledValue"] - sales["totals"]["returnValue"])
    equal("sale_cost", sales["totals"]["costOfGoods"], Decimal(accounts[0]["store_recognized_sale_cost"]))
    equal("inventory_sale_cost", -inventory["totals"]["sale"], Decimal(accounts[0]["store_issued_sale_cost"]))
    print("issued_not_recognized_cost", Decimal(accounts[0]["store_issued_sale_cost"]) - Decimal(accounts[0]["store_recognized_sale_cost"]))
    statement = report("financial")
    totals = statement["total"]
    cash = statement["cash"]["totals"]
    sold = statement["sales"]["totals"]
    for key in ("fromDate", "toDate"):
        equal(key, sales[key], statement[key])
    for key, value in sold.items():
        equal(key, value, sales["totals"][key])
    for key, field in (("orderCount", "store_orders"), ("fulfilledValue", "store_sales"),
                       ("discount", "store_discounts"), ("returnValue", "store_returns")):
        equal("order_control_" + key, sold[key], Decimal(accounts[0][field]))
    for key in ("fulfilledValue", "discount", "returnValue", "netSales", "costOfGoods", "grossProfit"):
        equal("daily_" + key, sold[key], sum(row[key] for row in statement["sales"]["rows"]))
    equal("projected", statement["projected"], sum(x["projected"] for x in statement["positions"]))
    equal("list", statement["beforeDiscount"], sold["fulfilledValue"] + sold["discount"])
    equal("profit", sold["grossProfit"], sold["fulfilledValue"] - sold["costOfGoods"])
    equal("seasons", sum(x["outstanding"] for x in statement["seasons"]), total("current_balance"))
    equal("cash", cash["receivedAmount"], Decimal(accounts[0]["store_received"]))
    equal("refund", cash["refundedAmount"], Decimal(accounts[0]["store_refunded"]))
    equal("net", cash["netReceivedAmount"], cash["receivedAmount"] - cash["refundedAmount"])
    equal("collections", cash["debtRepaymentAmount"], total("received"))
    ledger = "opening issued paidPrincipal returned adjustments closing openingInterest regular late paidInterest waived closingInterest outstanding"
    customers = {x["farmerId"]: x for x in statement["customers"]}
    positions = {x["farmerId"]: x for x in statement["positions"]}
    for key in ledger.split():
        equal(key, totals[key], sum(x[key] for x in customers.values()))
    for row in accounts:
        x = customers[row["farmer_profile_id"]]
        pos = positions[row["farmer_profile_id"]]
        for field, column in zip("issued paidPrincipal closing regular late paidInterest waived closingInterest outstanding".split(),
                                 "original_principal principal_paid principal_due earned late_earned interest_paid interest_reduced interest_due current_balance".split()):
            equal(field, x[field], Decimal(row[column]))
        equal("principal_flow", x["closing"], x["opening"] + x["issued"] - x["paidPrincipal"] - x["returned"] + x["adjustments"])
        equal("interest_flow", x["closingInterest"], x["openingInterest"] + x["regular"] + x["late"]
              - x["paidInterest"] - x["waived"])
        equal("balance_flow", x["outstanding"], x["closing"] + x["closingInterest"], pos["used"])
        equal("hold", pos["held"], Decimal(row["held"]))
        equal("capacity", pos["available"], Decimal(row["raw_available"]), pos["limit"] - pos["used"] - pos["held"])

    def verify(kind, index, records, keys):
        with ZipFile(f"{prefix}-{kind}.xlsx") as book:
            xml = ElementTree.fromstring(book.read(f"xl/worksheets/sheet{index}.xml"))
            values = {c.get("r"): c.findtext("{*}v") for c in xml.findall(".//{*}c") if c.get("t", "n") == "n" and c.find("{*}v") is not None}
        expected = {chr(66 + j) + str(i): row[key] for i, row in enumerate(records, 3)
                    for j, key in enumerate(keys.split())}
        equal(f"{kind}-{index}-count", len(values), len(expected))
        for cell, value in expected.items():
            equal(f"{kind}-{index}-{cell}", Decimal(values[cell]), value)

    verify("debt", 1, statement["customers"] + [totals], ledger)
    verify("debt", 2, statement["positions"], "limit used held available projected")
    verify("debt", 3, statement["seasons"], "outstanding")
    verify("debt", 4, statement["aging"]["rows"], "notDue days1To30 days31To60 days61To90 over90 total")
    metrics = [statement["beforeDiscount"], sold["discount"], sold["fulfilledValue"], sold["returnValue"],
               sold["netSales"], sold["costOfGoods"], sold["grossProfit"], cash["receivedAmount"],
               cash["refundedAmount"], cash["netReceivedAmount"], totals["paidPrincipal"], totals["paidInterest"]]
    verify("revenue", 1, [{"value": x} for x in metrics], "value")
    verify("revenue", 2, statement["sales"]["rows"], "fulfilledValue discount returnValue netSales costOfGoods grossProfit")
    with ZipFile(f"{prefix}-inventory-movement.xlsx") as workbook:
        sheet = ElementTree.fromstring(workbook.read("xl/worksheets/sheet1.xml"))
        cells = {c.get("r"): c.findtext("{*}v") for c in sheet.findall(".//{*}c")}
    for i, row in enumerate(inventory["rows"], 4):
        for col, key in (("F", "stockIn"), ("G", "returnIn"), ("I", "sale")):
            equal(col + str(i), Decimal(cells[col + str(i)]), row[key]["quantity"])
        equal("closing_qty", Decimal(cells["L" + str(i)]), row["closingQuantity"])
        equal("closing_value", Decimal(cells["M" + str(i)]), row["closingValue"])
    equal("workbook_total", Decimal(cells["M" + str(4 + len(inventory["rows"]))]), inventory["totals"]["closingValue"])


if __name__ == "__main__":
    check(*sys.argv[1:])
