// Click-to-chat link only: the visitor reviews and sends the message. No API or credential.
export function businessWhatsapp(value:string|undefined):string|null {
 const digits=(value||'').replace(/[\s()+-]/g,'');
 // A bare Peruvian mobile number needs its country code to open the right chat.
 if(/^9\d{8}$/.test(digits))return '51'+digits;
 return /^[1-9]\d{9,14}$/.test(digits)?digits:null;
}
export function submissionWhatsappLink(number:string,submission:{id:string;eventDate:string;total:string}):string {
 // Keep names and identity documents out of the link: URLs stay in browser history.
 const lines=[
  `Hola, envié la solicitud ${submission.id.slice(0,8).toUpperCase()} desde E&A Cotiza.`,
  ...(submission.eventDate?[`Fecha del evento: ${submission.eventDate.split('-').reverse().join('/')}`]:[]),
  `Total de la propuesta: ${submission.total}`,
 ];
 return `https://wa.me/${number}?text=${encodeURIComponent(lines.join('\n'))}`;
}
