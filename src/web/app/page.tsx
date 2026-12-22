const CARDS = [
  ["Employees", "—", "HR Core arrives in Phase 1"],
  ["Present today", "—", "Time & attendance"],
  ["Leave requests", "—", "Awaiting approval"],
  ["Next payroll", "—", "Payroll + India tax engine"],
];
export default function Home() {
  return (<>
    <h1>Good morning</h1>
    <p className="muted">Phase 0 foundation: tenancy, auth and this responsive design system.
      Sign in with a demo workspace to verify tenant isolation.</p>
    <div className="grid">
      {CARDS.map(([title, value, note]) => (
        <section className="card" key={title}>
          <div className="muted">{title}</div><div className="stat">{value}</div>
          <div className="muted">{note}</div>
        </section>))}
    </div>
    <p><a href="/login">Go to sign in →</a></p>
  </>);
}
