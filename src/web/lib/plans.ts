/** Shown before anyone signs in, so it cannot wait for the API. Keep it the same as `PricingPlans` in Hcm.Domain/Platform.cs, which is what bills. */
export const PLANS = [
  { id: "starter", name: "Starter", price: 49, short: "People and leave", about: "People, leave and the employee app. For small teams." },
  { id: "growth", name: "Growth", price: 99, short: "Adds payroll and tax", about: "Everything in Starter, plus payroll, tax rules, compliance and integrations. From 10 people." },
  { id: "enterprise", name: "Enterprise", price: 199, short: "Adds sign-on and hiring", about: "Everything in Growth, plus single sign-on, hiring, reviews and priority support. From 50 people." },
];
