import {getSession} from '@/server/session';
import {AccountError} from '@/server/accounts';
import {accountInput,accountJson,accountFailure} from '@/server/account-http';
import {setSubmissionStatus} from '@/server/submissions';
import {isSubmissionStatus} from '@/lib/submission-status';
import {takeRateLimit} from '@/server/rate-limit';
export const runtime='nodejs';
export async function POST(request:Request,{params}:{params:Promise<{id:string}>}){
 try{
  const session=await getSession();if(!session)return accountJson({error:'Inicia sesión.'},401);
  if(session.role!=='admin')return accountJson({error:'Acceso exclusivo del administrador.'},403);
  const data=await accountInput(request);
  if(Object.keys(data).some(k=>k!=='status')||!isSubmissionStatus(data.status))throw new AccountError('Estado inválido.');
  const limit=takeRateLimit('admin:submission-status:'+session.owner,60,60);
  if(!limit.allowed)return accountJson({error:'Intenta más tarde.'},429,{'Retry-After':String(limit.retryAfter)});
  const submission=setSubmissionStatus((await params).id,data.status,session.owner);
  return submission?accountJson({status:submission.status}):accountJson({error:'Solicitud no encontrada.'},404);
 }catch(e){return accountFailure(e);}
}
