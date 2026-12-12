import {test,after} from 'node:test';
import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import type {AddressInfo} from 'node:net';
import {randomUUID} from 'node:crypto';
import {mkdtempSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {SignJWT,exportJWK,generateKeyPair} from 'jose';
import type {Configuration} from 'openid-client';
import {declaredRucSource,isDeclaredRuc} from '../lib/identity';
import {initialQuote,catalog,quoteSchema,totals,type Quote,type SavedQuote} from '../lib/quote';
import {businessWhatsapp,submissionWhatsappLink} from '../lib/whatsapp';
import {createAccount,authenticateAccount,disableAccount,getAccount,resetCustomerPassword,AccountError} from '../server/accounts';
import {grantedSessionScopes} from '../server/oidc';
import {verifyIdentity,RucError} from '../server/ruc';
import {closeDatabase} from '../server/store';
import {archiveQuote,archivedDocument,getSubmission,listSubmissions,setSubmissionStatus,submitQuote} from '../server/submissions';

const folder=mkdtempSync(join(tmpdir(),'cotiza-business-')),realFetch=globalThis.fetch;
Object.assign(process.env,{DATABASE_PATH:join(folder,'web.sqlite'),NODE_ENV:'development',API_BACKEND:'dotnet',API_BASE_URL:'http://127.0.0.1:8000',INTEGRATION_SERVICE_KEY:'x'.repeat(48)});
after(()=>{globalThis.fetch=realFetch;closeDatabase();rmSync(folder,{recursive:true,force:true});});
const person=():Quote=>({...initialQuote(),client:'Cliente sintético QA',clientDocument:'12345678',contact:'999999999',projectBrief:'Evento de prueba',event:'Evento de prueba',eventDate:initialQuote().issued,items:[{...catalog[0],id:randomUUID()}]});
const company=(patch:Partial<Quote>={}):Quote=>({...person(),clientType:'empresa',documentType:'ruc',clientDocument:'20999999990',client:'Empresa escrita a mano S.A.C.',...patch});
const source={ruc:'20999999990',legalName:'RAZÓN SOCIAL DE LA FUENTE',status:'ACTIVO',condition:'HABIDO',source:'Decolecta / SUNAT',checkedAt:'2026-12-12T10:00:00.000Z',demo:false};
const answer=(body:unknown,status:number)=>{globalThis.fetch=async()=>Response.json(body,{status});};

test('an unavailable RUC source keeps the typed company name as declared and unverified',async()=>{
 for(const status of [429,500,503]){
  answer({error:'x'},status);
  // A forged browser lookup must never survive as a verified identity.
  const verified=await verifyIdentity(company({clientLookup:{...source,legalName:'Empresa escrita a mano S.A.C.'}}));
  assert.equal(verified.client,'Empresa escrita a mano S.A.C.');
  assert.equal(verified.clientLookup?.source,declaredRucSource);
  assert.equal(verified.clientLookup?.status,'NO VERIFICADO');
  assert.ok(isDeclaredRuc(verified.clientLookup)&&quoteSchema.safeParse(verified).success);
 }
 globalThis.fetch=async()=>{throw new TypeError('offline');};
 assert.ok(isDeclaredRuc((await verifyIdentity(company())).clientLookup));
});
test('an available RUC source still rejects unknown documents and mismatched names',async()=>{
 const rejected=(status:number)=>(error:unknown)=>error instanceof RucError&&error.status===status;
 answer({error:'RUC no encontrado'},404);await assert.rejects(verifyIdentity(company()),rejected(404));
 answer(source,200);await assert.rejects(verifyIdentity(company()),rejected(400));
 const verified=await verifyIdentity(company({client:source.legalName}));
 assert.deepEqual(verified.clientLookup,source);assert.equal(isDeclaredRuc(verified.clientLookup),false);
 answer({error:'x'},503);await assert.rejects(verifyIdentity(company({clientDocument:'20999999991'})),rejected(400));
 assert.equal((await verifyIdentity(person())).clientLookup,undefined);
});
test('WhatsApp link accepts only a usable number and leaves personal data out',()=>{
 assert.equal(businessWhatsapp('900 000 000'),'51900000000');assert.equal(businessWhatsapp('+51 900-000-000'),'51900000000');
 for(const bad of [undefined,'','123','51900000000/../x','javascript:alert(1)','0'.repeat(11)])assert.equal(businessWhatsapp(bad),null);
 const link=new URL(submissionWhatsappLink('51900000000',{id:'abcdef12-0000-4000-8000-000000000000',eventDate:'2026-12-24',total:'S/ 100.00 & más'}));
 assert.equal(link.origin+link.pathname,'https://wa.me/51900000000');
 const text=link.searchParams.get('text')!;
 assert.match(text,/ABCDEF12/);assert.match(text,/24\/12\/2026/);assert.match(text,/S\/ 100\.00 & más/);assert.equal([...link.searchParams].length,1);
});
test('request status changes without altering the archived document',()=>{
 const quote=person(),saved:SavedQuote={id:randomUUID(),createdAt:new Date().toISOString(),quote,totalCents:totals(quote).total};
 archiveQuote('owner',saved);const sent=submitQuote('owner','Cliente QA',saved.id)!;
 assert.equal(sent.status,'new');
 for(const status of ['reviewing','accepted','rejected','new'] as const)assert.equal(setSubmissionStatus(sent.id,status,'admin')?.status,status);
 setSubmissionStatus(sent.id,'accepted','admin');
 assert.equal(listSubmissions().entries.find(row=>row.id===sent.id)?.status,'accepted');
 assert.equal(submitQuote('owner','Cliente QA',saved.id)?.status,'accepted');
 assert.deepEqual(getSubmission(sent.id)?.record,saved);assert.equal(archivedDocument('owner',saved.id)?.sha256,sent.pdfSha256);
 assert.equal(setSubmissionStatus(randomUUID(),'accepted','admin'),null);assert.equal(setSubmissionStatus('invalid','accepted','admin'),null);
});
test('administrator resets only active customers and closes their sessions',async()=>{
 const original='Original sample passphrase 123',changed='Temporary sample passphrase 456';
 const customer=await createAccount('reset_client',original,'Cliente'),admin=await createAccount('reset_admin',original,'Admin','admin');
 await resetCustomerPassword(customer.id,changed);
 assert.equal(getAccount(customer.id)?.authVersion,customer.authVersion+1);
 assert.equal(await authenticateAccount('reset_client',original),null);assert.ok(await authenticateAccount('reset_client',changed));
 await assert.rejects(resetCustomerPassword(customer.id,'short'),AccountError);
 const refused=(error:unknown)=>error instanceof AccountError&&error.status===404;
 await assert.rejects(resetCustomerPassword(admin.id,changed),refused);await assert.rejects(resetCustomerPassword(randomUUID(),changed),refused);
 assert.ok(await authenticateAccount('reset_admin',original));
 disableAccount(customer.id);await assert.rejects(resetCustomerPassword(customer.id,changed),refused);
});
test('session permissions omitted by the provider come only from a valid signed token',async()=>{
 globalThis.fetch=realFetch;
 const {publicKey,privateKey}=await generateKeyPair('RS256'),foreign=await generateKeyPair('RS256');
 const jwk={...await exportJWK(publicKey),kid:'test',alg:'RS256'};
 const server=createServer((_request,response)=>{response.setHeader('Content-Type','application/json');response.end(JSON.stringify({keys:[jwk]}));});
 await new Promise<void>(done=>server.listen(0,'127.0.0.1',done));
 const issuer=`http://127.0.0.1:${(server.address() as AddressInfo).port}`;
 const config={serverMetadata:()=>({issuer,jwks_uri:issuer+'/jwks'})} as unknown as Configuration;
 Object.assign(process.env,{API_BACKEND:'next',OIDC_AUDIENCE:'api',OIDC_ALLOW_LOCAL_HTTP:'true'});
 const token=(claims:{scope?:string;aud?:string;key?:CryptoKey;expires?:string}={})=>new SignJWT({scope:claims.scope??'openid quotes:read'}).setProtectedHeader({alg:'RS256',kid:'test'}).setIssuer(issuer).setAudience(claims.aud??'api').setSubject('alice').setIssuedAt().setExpirationTime(claims.expires??'5m').sign(claims.key??privateKey);
 const requested='openid quotes:read quotes:write',granted=async(value:string,subject='alice',returned?:unknown)=>grantedSessionScopes(requested,returned,value,subject,config);
 try{
  assert.deepEqual(await granted(await token()),['quotes:read']);
  assert.deepEqual(await granted(await token({scope:''})),[]);
  assert.deepEqual(await granted(await token(),'mallory'),[]);
  for(const bad of [await token({aud:'other'}),await token({key:foreign.privateKey}),await token({expires:'-5m'}),'not-a-token'])assert.deepEqual(await granted(bad),[]);
  assert.deepEqual(await granted('not-a-token','alice','quotes:write'),['quotes:write']);
 }finally{process.env.API_BACKEND='dotnet';server.closeAllConnections();await new Promise(done=>server.close(done));}
});
