# Tax rules: sources and sign-off

For the chartered accountant who checks the figures before the first live payroll, and for whoever updates them.

The built-in rules live in `TaxRuleSet.IndiaVersions` (`src/modules/Hcm.Domain/Payroll.cs`). A workspace can publish its own version under Tax rules, and a second person has to approve it. Each payslip records the version it used, and an approved payslip never changes.

The sources below are public articles, not the Acts or notifications themselves. **Nobody qualified has signed these off yet.**

## Built-in versions

| Version | From | What changed |
|---|---|---|
| 1 | 1 April 2025 | As first released. Kept unchanged because old payslips refer to it. |
| 2 | 1 April 2025 | Relief just above ₹12 lakh, surcharge, ESI rounds up, professional tax by income band |
| 3 | 1 April 2026 | Tax year 2026-27, Form 130 and Form 138 |
| 4 | 17 September 2026 | PF wage ceiling ₹25,000 |

## Rules in force

| Rule | Value | Source | Status |
|---|---|---|---|
| New regime slabs | 0, 5, 10, 15, 20, 25, 30% in steps of ₹4 lakh | [Taxmann on section 156](https://www.taxmann.com/post/blog/rebate-under-section-87a-section-156) | Confirm |
| Rebate, new regime | No tax up to ₹12 lakh of taxable income. Just above it, tax is at most the amount over ₹12 lakh. | Same | Confirm |
| Rebate, old regime | Up to ₹12,500, to ₹5 lakh | Same | Confirm |
| Standard deduction | ₹75,000 new, ₹50,000 old | Same as before the change | Confirm |
| Surcharge | 10% over ₹50 lakh, 15% over ₹1 crore, 25% over ₹2 crore, 37% over ₹5 crore in the old regime only, with marginal relief at each step | **None found** | **Must be checked** |
| Cess | 4% | Same as before the change | Confirm |
| PF | 12% each on basic pay, up to ₹25,000 from 17 September 2026. Employer share: 8.33% to pension, the rest to PF. | [Taxguru on S.O. 5109(E)](https://taxguru.in/corporate-law/epf-wage-ceiling-increased-rs-15-000-rs-25-000-employers.html) | Confirm |
| ESI | 0.75% and 3.25% up to ₹21,000 a month, each rounded up to the next rupee. Cover lasts to the end of the six-month contribution period. | Public guides | Confirm |
| Professional tax, Karnataka | Nothing below ₹25,000, then ₹200 a month and ₹300 in February | Public guides | Confirm |
| Professional tax, Maharashtra | ₹175 from ₹7,501, ₹200 from ₹10,001, ₹300 in February | Public guides | Confirm. The higher limit for women is **not** modelled. |
| Professional tax, Telangana and Andhra Pradesh | ₹150 from ₹15,001, ₹200 from ₹20,001 | Public guides | Confirm |
| Professional tax, West Bengal, Gujarat, Tamil Nadu, Kerala | See the code | **Not fully confirmed** | **Must be checked** |

## Due dates

TDS is due by the 7th of the next month, PF and ESI by the 15th. Form 138 is due on 31 July, 31 October, 31 January and 31 May. The due day for professional tax in each state (`ComplianceService.ProfessionalTaxDay`) is an assumption: **must be checked**. TDS for March has its own due date, which should be confirmed too.

## Questions for the accountant

1. **September 2026.** A month uses the rules in force on its last day, so the ₹25,000 ceiling applies to the whole of September. Should the first 16 days use ₹15,000?
2. **PF on basic pay only.** PF is worked out on basic, and basic can be 40% of pay. Under the labour codes, do allowances above half of total pay count as wages?
3. **Income tax each month.** Tax for the year is projected from pay so far and the current salary, then spread over the months left. A one-time change is therefore spread too. Is that acceptable?
4. **Other income and earlier employers.** Neither is included, so someone who joined mid-year may owe more at the end. How should it be declared?
5. **No PAN.** The app warns about a missing PAN. It does not deduct at the higher rate.
6. **Form 130.** The app gives the figures from approved payslips. It does not make the official form.

## Before the first live payroll

Run one past month for real people beside the current payroll, and compare every payslip. Add each case the accountant signs off to `PayrollTests.cs`, with their figures.
