import {getSession} from '@/server/session';
import {resetCustomerPassword,AccountError} from '@/server/accounts';
import {accountInput,accountJson,accountFailure} from '@/server/account-http';
import {takeRateLimit} from '@/server/rate-limit';
export const runtime='nodejs';
export async function POST(request:Request,{params}:{params:Promise<{id:string}>}){
 try{
  const session=await getSession();if(!session)return accountJson({error:'Inicia sesión.'},401);
  if(session.role!=='admin')return accountJson({error:'Acceso exclusivo del administrador.'},403);
  const data=await accountInput(request);
  if(Object.keys(data).some(k=>!['password','confirmation'].includes(k)))throw new AccountError('Solicitud inválida.');
  if(data.password!==data.confirmation)throw new AccountError('Las contraseñas no coinciden.');
  const limit=takeRateLimit('admin:reset-password:'+session.owner,20,3600);
  if(!limit.allowed)return accountJson({error:'Se alcanzó el límite temporal.'},429,{'Retry-After':String(limit.retryAfter)});
  await resetCustomerPassword((await params).id,data.password);
  return accountJson({ok:true});
 }catch(e){return accountFailure(e);}
}
