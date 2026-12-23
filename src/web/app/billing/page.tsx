"use client";
import { useEffect, useState } from "react";
import { authHeaders } from "../../lib/api";
const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:5000";
async function call(path:string, method="GET", body?:unknown){
  const res=await fetch(`${API}/api/v1${path}`,{method,headers:{"Content-Type":"application/json",...authHeaders()},
    body:body===undefined?undefined:JSON.stringify(body)});
  if(!res.ok) throw new Error((await res.json().catch(()=>({}))).error ?? "Request failed — sign in as admin and check the form.");
  return res.status===204?null:res.json();
}
const inr=(n:number)=>"₹"+n.toLocaleString("en-IN");

type Plan={id:string;name:string;pricePerEmployeeMonthly:number;minEmployees:number;features:string[]};
type Invoice={id:string;number:string;planId:string;employeeCount:number;subtotal:number;gst:number;total:number;status:string};
export default function BillingPage(){
  const[plans,setPlans]=useState<Plan[]>([]);const[invoices,setInvoices]=useState<Invoice[]>([]);const[msg,setMsg]=useState("");
  async function load(){try{setPlans(await call("/billing/plans"));
    const inv=await call("/billing/invoices").catch(()=>({invoices:[]}));setInvoices(inv.invoices??[]);}catch(e){setMsg(String((e as Error).message));}}
  useEffect(()=>{load();},[]);
  async function subscribe(planId:string){try{const d=await call("/billing/subscribe","POST",{planId});
    setMsg(`Subscribed. Invoice ${d.invoice?.number ?? ""} total ${d.invoice?inr(d.invoice.total):""} (incl. 18% GST).`);load();}
    catch(err){setMsg(String((err as Error).message));}}
  return(<><h1>Billing</h1>{msg&&<p role="status">{msg}</p>}
  <div className="grid">{plans.map(p=>(<section className="card" key={p.id}>
    <h2>{p.name}</h2><p className="stat">{inr(p.pricePerEmployeeMonthly)}<span className="muted" style={{fontSize:14}}>/employee/month</span></p>
    <p className="muted">Minimum {p.minEmployees} employees · +18% GST</p>
    <ul>{p.features.map(f=><li key={f}>{f}</li>)}</ul>
    <button className="btn btn-auto" onClick={()=>subscribe(p.id)}>Subscribe</button></section>))}</div>
  <h2>Invoices</h2><div className="grid">{invoices.map(i=>(<section className="card" key={i.id}>
    <strong>{i.number}</strong><p className="muted">{i.planId} · {i.employeeCount} employees</p>
    <p>Subtotal {inr(i.subtotal)} · GST {inr(i.gst)} · <strong>{inr(i.total)}</strong></p>
    <p><span className="badge">{i.status}</span></p></section>))}</div></>);
}
