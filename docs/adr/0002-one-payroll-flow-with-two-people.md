# ADR 0002: One payroll flow, with a second person
Status: Accepted (December 2026, after a full review)

Decision:
- A month has one payroll. A database constraint enforces it, not only the code.
- It moves Preview, PendingApproval, Approved, Paid, and then payslips are shared. Each step checks the one before it in the same transaction, so two people pressing at once can't both succeed.
- Whoever prepares a payroll can't approve it. Changes to salaries and bank accounts also need a second person. A workspace can turn this off, and that is recorded.
- Salaries have start dates and are never overwritten.
- Pay is worked out again when it is sent for approval. If anything changed since it was reviewed, it is refused.
- Endpoints are closed unless they say who may use them.
- PAN, bank and UAN numbers are encrypted, not masked, because the bank file and returns need them. Showing one needs a reason and is recorded.
- The API uses a database role that owns nothing, so Row-Level Security applies to it.

Why: the review found that people could be paid twice, that leavers were paid, and that one person could do everything alone.

Consequence: a workspace needs two people who can sign in before it can run payroll, unless the owner turns second approval off.

Hiring, assets, goals and integrations get no new features until this flow has paid real people correctly.
