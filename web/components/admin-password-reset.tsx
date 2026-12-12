'use client';
import {useState} from 'react';
export function AdminPasswordReset({id,username}:{id:string;username:string}){
 const [busy,setBusy]=useState(false),[message,setMessage]=useState(''),[error,setError]=useState('');
 async function submit(event:React.FormEvent<HTMLFormElement>){
  event.preventDefault();if(busy)return;
  const form=event.currentTarget,data=Object.fromEntries(new FormData(form));setBusy(true);setError('');setMessage('');
  try{
   const response=await fetch(`/api/admin/accounts/${id}/password`,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)}),result=await response.json();
   if(!response.ok)throw new Error(result.error||'No se pudo restablecer la contraseña.');
   form.reset();setMessage('Contraseña restablecida. Comunícala por un canal privado y pide cambiarla en Mi cuenta. Las sesiones abiertas se cerraron.');
  }catch(e){setError(e instanceof Error?e.message:'No se pudo restablecer la contraseña.');}
  finally{setBusy(false);}
 }
 return <details><summary aria-label={`Restablecer contraseña de ${username}`}>Restablecer contraseña</summary><form className="admin-customer-form" onSubmit={submit}><label>Password temporal *<input name="password" type="password" required minLength={15} maxLength={128} autoComplete="new-password"/></label><label>Repite el Password *<input name="confirmation" type="password" required minLength={15} maxLength={128} autoComplete="new-password"/></label><small>Usa entre 15 y 128 caracteres.</small>{error&&<p className="error" role="alert">{error}</p>}{message&&<p role="status">{message}</p>}<button className="btn" disabled={busy}>{busy?'Guardando…':'Restablecer'}</button></form></details>;
}
