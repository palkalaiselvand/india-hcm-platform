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

type Job={id:string;title:string;department:string;location?:string;openings:number;status:string};
export default function RecruitmentPage(){
  const[jobs,setJobs]=useState<Job[]>([]);const[msg,setMsg]=useState("");
  const[j,setJ]=useState({title:"",department:"Engineering",location:"Coimbatore",openings:1});
  const[c,setC]=useState({jobId:"",name:"",email:"",expectedCtc:1200000});
  const[stage,setStage]=useState({candidateId:"",stage:"Screening"});
  async function load(){try{const d=await call("/jobs");setJobs(d);if(d[0])setC(v=>({...v,jobId:v.jobId||d[0].id}));}catch(e){setMsg(String((e as Error).message));}}
  useEffect(()=>{load();},[]);
  async function addJob(e:React.FormEvent){e.preventDefault();try{await call("/jobs","POST",j);setMsg("Job posted.");load();}catch(err){setMsg(String((err as Error).message));}}
  async function addCandidate(e:React.FormEvent){e.preventDefault();try{const d=await call(`/jobs/${c.jobId}/candidates`,"POST",{name:c.name,email:c.email,expectedCtc:c.expectedCtc});
    setStage(s=>({...s,candidateId:d.id}));setMsg(`Candidate added. ID: ${d.id}`);}catch(err){setMsg(String((err as Error).message));}}
  async function move(e:React.FormEvent){e.preventDefault();try{await call(`/candidates/${stage.candidateId}/stage`,"POST",{stage:stage.stage});
    setMsg(stage.stage==="Hired"?"Hired — onboarding case created automatically.":`Moved to ${stage.stage}.`);}catch(err){setMsg(String((err as Error).message));}}
  return(<><h1>Recruitment</h1>{msg&&<p role="status">{msg}</p>}
  <section className="card"><h2>Post a job</h2><form onSubmit={addJob}>
    <div className="field"><label>Title</label><input required value={j.title} onChange={e=>setJ({...j,title:e.target.value})}/></div>
    <div className="field"><label>Department</label><input value={j.department} onChange={e=>setJ({...j,department:e.target.value})}/></div>
    <div className="field"><label>Location</label><input value={j.location} onChange={e=>setJ({...j,location:e.target.value})}/></div>
    <div className="field"><label>Openings</label><input type="number" min={1} value={j.openings} onChange={e=>setJ({...j,openings:+e.target.value})}/></div>
    <button className="btn btn-auto">Post job</button></form></section>
  <h2>Open jobs</h2><div className="grid">{jobs.map(x=>(<section className="card" key={x.id}>
    <strong>{x.title}</strong><p className="muted">{x.department} · {x.location} · {x.openings} opening(s)</p>
    <p><span className="badge">{x.status}</span></p><p className="muted">Job ID: {x.id}</p></section>))}</div>
  <section className="card"><h2>Add candidate</h2><form onSubmit={addCandidate}>
    <div className="field"><label>Job ID</label><input required value={c.jobId} onChange={e=>setC({...c,jobId:e.target.value})}/></div>
    <div className="field"><label>Name</label><input required value={c.name} onChange={e=>setC({...c,name:e.target.value})}/></div>
    <div className="field"><label>Email</label><input type="email" required value={c.email} onChange={e=>setC({...c,email:e.target.value})}/></div>
    <div className="field"><label>Expected CTC (₹/year)</label><input type="number" value={c.expectedCtc} onChange={e=>setC({...c,expectedCtc:+e.target.value})}/></div>
    <button className="btn btn-auto">Add candidate</button></form></section>
  <section className="card"><h2>Move candidate</h2><form onSubmit={move}>
    <div className="field"><label>Candidate ID</label><input required value={stage.candidateId} onChange={e=>setStage({...stage,candidateId:e.target.value})}/></div>
    <div className="field"><label>Stage (Applied, Screening, Interview, Offer, Hired, Rejected)</label>
    <input value={stage.stage} onChange={e=>setStage({...stage,stage:e.target.value})}/></div>
    <button className="btn btn-auto">Move</button></form></section></>);
}
