
const LINKS=[["Performance","/performance","Goals and reviews"],["Recruitment","/recruitment","Jobs and candidate pipeline"],
["Assets","/assets","Laptops and equipment"],["Expenses & Documents","/expenses","Claims and masked documents"],
["Holidays & Shifts","/calendar","Holiday calendar and shifts"],["Billing","/billing","Plans and GST invoices"],
["Marketplace","/marketplace","Integrations and API keys"],["Import employees","/employees/import","CSV import with dry-run"],
["My Payslips","/me","Employee self-service"],["Sign in","/login","Switch workspace"]];
export default function MorePage(){return(<><h1>More</h1><div className="grid">
{LINKS.map(([label,href,desc])=>(<section className="card" key={href}>
<a href={href}><strong>{label}</strong></a><p className="muted">{desc}</p></section>))}
</div></>);}
