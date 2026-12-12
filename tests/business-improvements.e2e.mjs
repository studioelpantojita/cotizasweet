// Company quote with an unavailable RUC source, WhatsApp notice and administrator tools.
// Requires the local stack without a working RUC provider and with BUSINESS_WHATSAPP set.
import assert from 'node:assert/strict';
import {createRequire} from 'node:module';
import {resolve,dirname} from 'node:path';
import {fileURLToPath} from 'node:url';
import {mkdirSync,readFileSync,writeFileSync} from 'node:fs';
import {randomBytes} from 'node:crypto';

const root=resolve(dirname(fileURLToPath(import.meta.url)),'..');
const origin=process.env.E2E_ORIGIN||'http://127.0.0.1:3370';
assert.ok(/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(origin),'Synthetic test is restricted to loopback');
const {accounts}=JSON.parse(readFileSync(process.env.E2E_CREDENTIALS_FILE||resolve(root,'.local/review-accounts.json'),'utf8'));
const require=createRequire(resolve(root,'web/package.json'));
const {chromium}=require('playwright');
const out=resolve(root,'tests/artifacts/business-improvements');mkdirSync(out,{recursive:true});
const browser=await chromium.launch({headless:true,...(process.env.E2E_BROWSER_PATH?{executablePath:process.env.E2E_BROWSER_PATH}:process.env.E2E_BROWSER_CHANNEL?{channel:process.env.E2E_BROWSER_CHANNEL}:{})});
const checks=[],errors=[],name='EMPRESA SINTÉTICA QA S.A.C.';
const check=(label,condition)=>{assert.ok(condition,label);checks.push(label);};
async function open(){const context=await browser.newContext({viewport:{width:1440,height:1000}}),page=await context.newPage();page.setDefaultTimeout(60000);page.on('pageerror',error=>errors.push(error.message));return page;}
async function signIn(page,username,password,path){
 await page.goto(origin+'/auth/login');
 await page.locator('input[name="username"]').fill(username);await page.locator('input[name="password"]').fill(password);
 await page.locator('form').getByRole('button',{name:'Acceder',exact:true}).click();
 await page.waitForURL(url=>url.pathname===path);
}
const step=async(page,index)=>{await page.getByRole('navigation',{name:'Pasos de la cotización'}).getByRole('button').nth(index).click();await page.locator('#quote-step-'+index).waitFor({state:'visible'});};
try{
 const customer=accounts.find(a=>a.role==='customer'),admin=accounts.find(a=>a.role==='admin');
 const page=await open();await signIn(page,customer.username,customer.password,'/cotizar');
 const quote=JSON.parse(readFileSync(resolve(root,'contracts/example-quote.json'),'utf8'));
 const today=new Date().toLocaleDateString('en-CA',{timeZone:'America/Lima'}),later=new Date(today+'T12:00:00Z');later.setUTCDate(later.getUTCDate()+21);
 Object.assign(quote,{issued:today,eventDate:today,validUntil:later.toISOString().slice(0,10)});
 await page.evaluate(value=>sessionStorage.setItem('ea-pastry-draft',JSON.stringify(value)),quote);
 await page.reload();await step(page,0);
 await page.locator('#client-type').click();await page.getByRole('option',{name:'Empresa',exact:true}).click();
 const field=page.locator('#client-name');
 check('Company name starts locked to the RUC source',await field.getAttribute('readonly')!==null);
 await page.locator('#client-document').fill('20999999990');
 await page.getByText('Puedes escribir la razón social',{exact:false}).waitFor();
 check('Unavailable source unlocks the company name',await field.getAttribute('readonly')===null);
 await field.pressSequentially(name);
 await page.getByText('Razón social escrita a mano',{exact:false}).waitFor();
 check('Typing keeps the whole name',await field.inputValue()===name);
 await page.screenshot({path:resolve(out,'empresa-manual.png')});
 await step(page,3);
 check('WhatsApp notice is hidden before sending',await page.getByRole('link',{name:'Avisar por WhatsApp'}).count()===0);
 const saved=page.waitForResponse(r=>new URL(r.url()).pathname==='/api/quotes'&&r.request().method()==='POST'),download=page.waitForEvent('download');
 await page.getByRole('button',{name:'Guardar y descargar PDF',exact:true}).click();
 const response=await saved,record=await response.json();check('Company quotation is saved',response.status()===201&&record.quote.client===name);
 check('Stored identity is marked as unverified',record.quote.clientLookup.status==='NO VERIFICADO');
 await (await download).saveAs(resolve(out,'empresa-manual.pdf'));
 await page.getByRole('button',{name:'Enviar Cotización',exact:true}).click();
 const link=page.getByRole('link',{name:'Avisar por WhatsApp'});await link.waitFor();
 const href=new URL(await link.getAttribute('href')),request=/solicitud ([0-9A-F]{8})/.exec(href.searchParams.get('text'))?.[1];
 check('WhatsApp link names the request and no client data',href.origin==='https://wa.me'&&!!request&&!href.href.includes('20999999990')&&!decodeURIComponent(href.href).includes(name));
 await link.scrollIntoViewIfNeeded();await page.screenshot({path:resolve(out,'whatsapp.png')});

 const panel=await open();await signIn(panel,admin.username,admin.password,'/admin');
 const row=panel.locator('tr').filter({hasText:request}).or(panel.locator('tr').filter({hasText:name})).first();
 check('Administrator sees the unverified RUC',await row.getByText('RUC 20999999990 no verificado').count()===1);
 const status=panel.getByLabel('Estado de la solicitud '+request);
 check('A request starts as new',await status.inputValue()==='new');
 await status.selectOption('accepted');await panel.getByText('Estado guardado.').waitFor();
 await panel.reload();check('Request status persists',await status.inputValue()==='accepted');
 await panel.screenshot({path:resolve(out,'panel.png'),fullPage:true});

 const user='qa_'+randomBytes(6).toString('hex'),first=randomBytes(18).toString('base64url'),second=randomBytes(18).toString('base64url');
 const created=await panel.evaluate(async body=>(await fetch('/api/admin/accounts',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)})).status,{username:user,password:first,displayName:'QA restablecer'});
 check('Temporary customer created',created===201);await panel.reload();
 const account=panel.locator('tr').filter({hasText:user});await account.locator('summary').click();
 await account.locator('input[name="password"]').fill(second);await account.locator('input[name="confirmation"]').fill(second);
 await account.getByRole('button',{name:'Restablecer',exact:true}).click();await account.getByText('Contraseña restablecida.',{exact:false}).waitFor();
 await account.screenshot({path:resolve(out,'restablecer.png')});
 const own=panel.locator('tr').filter({hasText:'Administrador'});check('Administrators are not resettable here',await own.locator('summary').count()===0);
 const fresh=await open();await signIn(fresh,user,second,'/cotizar');check('Customer enters with the temporary password',true);
 await panel.setViewportSize({width:390,height:844});
 check('Administration does not overflow on a phone',await panel.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth));
 check('No uncaught browser errors',errors.length===0);
 writeFileSync(resolve(out,'result.json'),JSON.stringify({status:'passed',checks},null,2));
 console.log(JSON.stringify({status:'passed',checks:checks.length}));
}catch(error){console.error('Completed checks:',checks,'\nPage errors:',errors);for(const context of browser.contexts())for(const page of context.pages())await page.screenshot({path:resolve(out,'failure-'+Date.now()+'.png')}).catch(()=>{});throw error;}
finally{await browser.close();}
