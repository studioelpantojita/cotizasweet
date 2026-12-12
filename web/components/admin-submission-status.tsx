'use client';
import {useState} from 'react';
import {submissionStatuses,submissionStatusLabels,type SubmissionStatus} from '@/lib/submission-status';
export function AdminSubmissionStatus({id,initial}:{id:string;initial:SubmissionStatus}){
 const [status,setStatus]=useState(initial),[busy,setBusy]=useState(false),[message,setMessage]=useState(''),[error,setError]=useState('');
 async function change(next:SubmissionStatus){
  const previous=status;setStatus(next);setBusy(true);setMessage('');setError('');
  try{
   const response=await fetch(`/api/admin/submissions/${id}/status`,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({status:next})}),result=await response.json();
   if(!response.ok)throw new Error(result.error||'No se pudo guardar el estado.');
   setMessage('Estado guardado.');
  }catch(e){setStatus(previous);setError(e instanceof Error?e.message:'No se pudo guardar el estado.');}
  finally{setBusy(false);}
 }
 return <div className="admin-status-field"><select aria-label={`Estado de la solicitud ${id.slice(0,8).toUpperCase()}`} value={status} disabled={busy} onChange={e=>void change(e.target.value as SubmissionStatus)}>{submissionStatuses.map(value=><option key={value} value={value}>{submissionStatusLabels[value]}</option>)}</select>{message&&<p role="status">{message}</p>}{error&&<p className="error" role="alert">{error}</p>}</div>;
}
