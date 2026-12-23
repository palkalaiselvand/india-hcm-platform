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

type Holiday={id:string;date:string;name:string;kind:string};
type Shift={id:string;name:string;start:string;end:string;graceMinutes:number};
export default function CalendarPage(){
  const[year,setYear]=useState(new Date().getFullYear()+1);
  const[holidays,setHolidays]=useState<Holiday[]>([]);const[shifts,setShifts]=useState<Shift[]>([]);const[msg,setMsg]=useState("");
  const[h,setH]=useState({date:"",name:"",kind:"Company"});
  const[s,setS]=useState({name:"General",start:"09:00",end:"18:00",graceMinutes:15});
  async function load(){try{setHolidays(await call(`/holidays?year=${year}`));setShifts(await call("/shifts"));}
    catch(e){setMsg(String((e as Error).message));}}
  useEffect(()=>{load();},[year]);
  async function seed(){try{await call(`/holidays/seed-india/${year}`,"POST");setMsg(`India national holidays seeded for ${year}.`);load();}
    catch(err){setMsg(String((err as Error).message));}}
  async function addHoliday(e:React.FormEvent){e.preventDefault();try{await call("/holidays","POST",h);setMsg("Holiday added.");load();}
    catch(err){setMsg(String((err as Error).message));}}
  async function addShift(e:React.FormEvent){e.preventDefault();try{await call("/shifts","POST",s);setMsg("Shift added.");load();}
    catch(err){setMsg(String((err as Error).message));}}
  return(<><h1>Holidays &amp; Shifts</h1>{msg&&<p role="status">{msg}</p>}
  <div className="toolbar"><input type="number" aria-label="Year" value={year} onChange={e=>setYear(+e.target.value)}/>
  <button className="btn btn-auto" onClick={seed}>Seed India holidays {year}</button></div>
  <div className="grid">{holidays.map(x=>(<section className="card" key={x.id}>
    <strong>{x.name}</strong><p className="muted">{x.date} · {x.kind}</p></section>))}</div>
  <section className="card"><h2>Add holiday</h2><form onSubmit={addHoliday}>
    <div className="field"><label>Date</label><input type="date" required value={h.date} onChange={e=>setH({...h,date:e.target.value})}/></div>
    <div className="field"><label>Name</label><input required value={h.name} onChange={e=>setH({...h,name:e.target.value})}/></div>
    <button className="btn btn-auto">Add holiday</button></form></section>
  <h2>Shifts</h2><div className="grid">{shifts.map(x=>(<section className="card" key={x.id}>
    <strong>{x.name}</strong><p className="muted">{x.start} – {x.end} · grace {x.graceMinutes} min</p></section>))}</div>
  <section className="card"><h2>Add shift</h2><form onSubmit={addShift}>
    <div className="field"><label>Name</label><input value={s.name} onChange={e=>setS({...s,name:e.target.value})}/></div>
    <div className="field"><label>Start</label><input type="time" value={s.start} onChange={e=>setS({...s,start:e.target.value})}/></div>
    <div className="field"><label>End</label><input type="time" value={s.end} onChange={e=>setS({...s,end:e.target.value})}/></div>
    <div className="field"><label>Grace minutes</label><input type="number" min={0} value={s.graceMinutes} onChange={e=>setS({...s,graceMinutes:+e.target.value})}/></div>
    <button className="btn btn-auto">Add shift</button></form></section></>);
}
