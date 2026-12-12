import {isValidRuc,clientDocumentType,declaredRucIdentity} from '@/lib/identity';
import {rucIdentitySchema,type Quote} from '@/lib/quote';
import {serviceBaseUrl} from './config';
export class RucError extends Error {
 constructor(message:string,public status=503,public retryAfter?:number){super(message);}
}
function rucRetryAfter(value:string|null){
 const seconds=value&&/^\d{1,5}$/.test(value)?Number(value):0;
 return seconds>=1&&seconds<=86400?seconds:60;
}
export async function lookupRuc(ruc:string){
 if(!isValidRuc(ruc))throw new RucError('Ingresa un RUC válido, incluido su dígito verificador.',400);
 const secret=process.env.INTEGRATION_SERVICE_KEY||'';
 if(secret.length<32)throw new RucError('La consulta RUC no está configurada en el servidor.');
 const base=process.env.API_BACKEND==='dotnet'?process.env.API_BASE_URL:process.env.RUC_SERVICE_URL;
 let url:URL;
 try{url=new URL('/api/clients/ruc/'+ruc,serviceBaseUrl(base||'http://127.0.0.1:8001'));}catch{throw new RucError('La URL del servicio RUC no es válida o requiere HTTPS.');}
 try{
  const response=await fetch(url,{headers:{'X-Service-Key':secret},cache:'no-store',redirect:'error',signal:AbortSignal.timeout(15000)});
  if(response.status===429)throw new RucError('Se alcanzó el límite de consultas RUC. Intenta más tarde.',429,rucRetryAfter(response.headers.get('Retry-After')));
  const data=await response.json();
  if(!response.ok)throw new RucError(typeof data.error==='string'?data.error:'No se pudo consultar el RUC.',[400,404].includes(response.status)?response.status:503);
  const parsed=rucIdentitySchema.safeParse(data);
  if(!parsed.success||parsed.data.ruc!==ruc)throw new RucError('La fuente devolvió una respuesta RUC incongruente.');
  return parsed.data;
 }catch(e){if(e instanceof RucError)throw e;throw new RucError('La consulta RUC no está disponible. Vuelve a intentarlo.');}
}
export async function verifyIdentity(quote:Quote):Promise<Quote>{
 const documentType=clientDocumentType(quote);
 if(documentType!=='ruc')return {...quote,documentType,clientLookup:undefined};
 let clientLookup;
 try{clientLookup=await lookupRuc(quote.clientDocument);}
 catch(e){
  // An unavailable source must not block a company quote. The name is kept as declared
  // and unverified; invalid or unknown RUCs and mismatched names are still rejected.
  if(!(e instanceof RucError)||![429,503].includes(e.status))throw e;
  return {...quote,documentType,clientLookup:declaredRucIdentity(quote.clientDocument,quote.client.trim())};
 }
 if(quote.client.trim()!==clientLookup.legalName)throw new RucError('El nombre no coincide con el RUC. Vuelve a consultar el documento.',400);
 return {...quote,documentType,client:clientLookup.legalName,clientLookup};
}
