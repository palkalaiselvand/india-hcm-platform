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

type Expense={id:string;employeeCode:string;category:string;amount:number;expenseDate:string;description?:string;status:string};
type Doc={id:string;employeeCode:string;docType:string;maskedNumber:string;fileName?:string};
export default function ExpensesPage(){
  const[items,setItems]=useState<Expense[]>([]);const[docs,setDocs]=useState<Doc[]>([]);const[msg,setMsg]=useState("");
  const[x,setX]=useState({employeeCode:"TN-001",category:"Travel",amount:1000,expenseDate:"",description:""});
  const[d,setD]=useState({employeeCode:"TN-001",docType:"PAN",number:"",fileName:""});
  async function load(){try{setItems(await call("/expenses"));setDocs(await call("/documents"));}catch(e){setMsg(String((e as Error).message));}}
  useEffect(()=>{load();},[]);
  async function add(e:React.FormEvent){e.preventDefault();try{await call("/expenses","POST",x);setMsg("Claim submitted.");load();}catch(err){setMsg(String((err as Error).message));}}
  async function decide(id:string,decision:string){try{await call(`/expenses/${id}/decision`,"POST",{decision});load();}catch(err){setMsg(String((err as Error).message));}}
  async function addDoc(e:React.FormEvent){e.preventDefault();try{await call("/documents","POST",d);
    setMsg("Document saved — only the masked number is stored, never the raw number.");setD({...d,number:""});load();}catch(err){setMsg(String((err as Error).message));}}
  const total=items.filter(i=>i.status==="Approved").reduce((s,i)=>s+i.amount,0);
  return(<><h1>Expenses &amp; Documents</h1>{msg&&<p role="status">{msg}</p>}
  <p>Approved total: <strong>{inr(total)}</strong></p>
  <section className="card"><h2>New claim</h2><form onSubmit={add}>
    <div className="field"><label>Employee code</label><input value={x.employeeCode} onChange={e=>setX({...x,employeeCode:e.target.value})}/></div>
    <div className="field"><label>Category</label><input value={x.category} onChange={e=>setX({...x,category:e.target.value})}/></div>
    <div className="field"><label>Amount (₹)</label><input type="number" min={1} value={x.amount} onChange={e=>setX({...x,amount:+e.target.value})}/></div>
    <div className="field"><label>Date</label><input type="date" required value={x.expenseDate} onChange={e=>setX({...x,expenseDate:e.target.value})}/></div>
    <div className="field"><label>Description</label><input value={x.description} onChange={e=>setX({...x,description:e.target.value})}/></div>
    <button className="btn btn-auto">Submit claim</button></form></section>
  <h2>Claims</h2><div className="grid">{items.map(i=>(<section className="card" key={i.id}>
    <strong>{inr(i.amount)}</strong><p className="muted">{i.employeeCode} · {i.category} · {i.expenseDate}</p>
    {i.description&&<p>{i.description}</p>}<p><span className="badge">{i.status}</span></p>
    {i.status==="Pending"&&<div className="toolbar">
      <button className="btn btn-auto" onClick={()=>decide(i.id,"Approved")}>Approve</button>
      <button className="btn btn-auto" onClick={()=>decide(i.id,"Rejected")}>Reject</button></div>}</section>))}</div>
  <section className="card"><h2>Add document (masked storage)</h2><form onSubmit={addDoc}>
    <div className="field"><label>Employee code</label><input value={d.employeeCode} onChange={e=>setD({...d,employeeCode:e.target.value})}/></div>
    <div className="field"><label>Type (PAN, Aadhaar, Passport…)</label><input value={d.docType} onChange={e=>setD({...d,docType:e.target.value})}/></div>
    <div className="field"><label>Number (stored masked only)</label><input required value={d.number} onChange={e=>setD({...d,number:e.target.value})}/></div>
    <button className="btn btn-auto">Save document</button></form></section>
  <h2>Documents</h2><div className="grid">{docs.map(i=>(<section className="card" key={i.id}>
    <strong>{i.docType}</strong><p className="muted">{i.employeeCode}</p><p>{i.maskedNumber}</p></section>))}</div></>);
}
