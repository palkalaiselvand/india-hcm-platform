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

type Asset={id:string;assetTag:string;name:string;category?:string;status:string;assignedTo?:string};
export default function AssetsPage(){
  const[assets,setAssets]=useState<Asset[]>([]);const[msg,setMsg]=useState("");
  const[a,setA]=useState({assetTag:"",name:"",category:"Laptop"});const[code,setCode]=useState("TN-001");
  async function load(){try{setAssets(await call("/assets"));}catch(e){setMsg(String((e as Error).message));}}
  useEffect(()=>{load();},[]);
  async function add(e:React.FormEvent){e.preventDefault();try{await call("/assets","POST",a);setMsg("Asset added.");load();}catch(err){setMsg(String((err as Error).message));}}
  async function assign(id:string,employeeCode:string|null){try{await call(`/assets/${id}/assign`,"POST",{employeeCode});
    setMsg(employeeCode?`Assigned to ${employeeCode}.`:"Returned to stock.");load();}catch(err){setMsg(String((err as Error).message));}}
  return(<><h1>Assets</h1>{msg&&<p role="status">{msg}</p>}
  <div className="field" style={{maxWidth:320}}><label>Assign to employee code</label>
  <input value={code} onChange={e=>setCode(e.target.value)}/></div>
  <section className="card"><h2>Add asset</h2><form onSubmit={add}>
    <div className="field"><label>Asset tag (unique)</label><input required value={a.assetTag} onChange={e=>setA({...a,assetTag:e.target.value})}/></div>
    <div className="field"><label>Name</label><input required value={a.name} onChange={e=>setA({...a,name:e.target.value})}/></div>
    <div className="field"><label>Category</label><input value={a.category} onChange={e=>setA({...a,category:e.target.value})}/></div>
    <button className="btn btn-auto">Add asset</button></form></section>
  <h2>Inventory</h2><div className="grid">{assets.map(x=>(<section className="card" key={x.id}>
    <strong>{x.name}</strong><p className="muted">{x.assetTag} · {x.category}</p>
    <p><span className="badge">{x.status}</span>{x.assignedTo?` · ${x.assignedTo}`:""}</p>
    <div className="toolbar"><button className="btn btn-auto" onClick={()=>assign(x.id,code)}>Assign</button>
    <button className="btn btn-auto" onClick={()=>assign(x.id,null)}>Return</button></div></section>))}</div></>);
}
