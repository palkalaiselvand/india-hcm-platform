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

type Goal={id:string;employeeCode:string;title:string;weightage:number;progress:number;status:string;dueDate:string};
type Review={id:string;employeeCode:string;cycle:string;selfRating:number;managerRating:number;comments?:string};
export default function PerformancePage(){
  const[goals,setGoals]=useState<Goal[]>([]);const[reviews,setReviews]=useState<Review[]>([]);const[msg,setMsg]=useState("");
  const[g,setG]=useState({employeeCode:"TN-001",title:"",weightage:50,dueDate:""});
  const[r,setR]=useState({employeeCode:"TN-001",cycle:"FY2026-27",selfRating:4,managerRating:4,comments:""});
  async function load(){try{setGoals(await call("/goals"));setReviews(await call("/reviews"));}catch(e){setMsg(String((e as Error).message));}}
  useEffect(()=>{load();},[]);
  async function addGoal(e:React.FormEvent){e.preventDefault();try{await call("/goals","POST",g);setMsg("Goal added.");load();}catch(err){setMsg(String((err as Error).message));}}
  async function progress(id:string,p:number){try{await call(`/goals/${id}/progress`,"POST",{progress:p});load();}catch(err){setMsg(String((err as Error).message));}}
  async function addReview(e:React.FormEvent){e.preventDefault();try{await call("/reviews","POST",r);setMsg("Review saved.");load();}catch(err){setMsg(String((err as Error).message));}}
  return(<><h1>Performance</h1>{msg&&<p role="status">{msg}</p>}
  <section className="card"><h2>Add goal</h2><form onSubmit={addGoal}>
    <div className="field"><label>Employee code</label><input value={g.employeeCode} onChange={e=>setG({...g,employeeCode:e.target.value})}/></div>
    <div className="field"><label>Title</label><input required value={g.title} onChange={e=>setG({...g,title:e.target.value})}/></div>
    <div className="field"><label>Weightage % (total must stay ≤ 100)</label><input type="number" min={1} max={100} value={g.weightage} onChange={e=>setG({...g,weightage:+e.target.value})}/></div>
    <div className="field"><label>Due date</label><input type="date" required value={g.dueDate} onChange={e=>setG({...g,dueDate:e.target.value})}/></div>
    <button className="btn btn-auto">Add goal</button></form></section>
  <h2>Goals</h2><div className="grid">{goals.map(x=>(<section className="card" key={x.id}>
    <strong>{x.title}</strong><p className="muted">{x.employeeCode} · {x.weightage}% · due {x.dueDate}</p>
    <p><span className="badge">{x.status}</span> {x.progress}%</p>
    <div className="toolbar">{[25,50,75,100].map(p=><button key={p} className="btn btn-auto" onClick={()=>progress(x.id,p)}>{p}%</button>)}</div>
  </section>))}</div>
  <section className="card"><h2>Add review</h2><form onSubmit={addReview}>
    <div className="field"><label>Employee code</label><input value={r.employeeCode} onChange={e=>setR({...r,employeeCode:e.target.value})}/></div>
    <div className="field"><label>Cycle</label><input value={r.cycle} onChange={e=>setR({...r,cycle:e.target.value})}/></div>
    <div className="field"><label>Self rating (0–5)</label><input type="number" min={0} max={5} value={r.selfRating} onChange={e=>setR({...r,selfRating:+e.target.value})}/></div>
    <div className="field"><label>Manager rating (0–5)</label><input type="number" min={0} max={5} value={r.managerRating} onChange={e=>setR({...r,managerRating:+e.target.value})}/></div>
    <div className="field"><label>Comments</label><input value={r.comments} onChange={e=>setR({...r,comments:e.target.value})}/></div>
    <button className="btn btn-auto">Save review</button></form></section>
  <h2>Reviews</h2><div className="grid">{reviews.map(x=>(<section className="card" key={x.id}>
    <strong>{x.employeeCode}</strong><p className="muted">{x.cycle}</p>
    <p>Self {x.selfRating}/5 · Manager {x.managerRating}/5</p>{x.comments&&<p>{x.comments}</p>}</section>))}</div></>);
}
