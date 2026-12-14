// Single-process, ephemeral OAuth broker behind a trusted HTTPS reverse proxy.
// No file API, cookies from Baidu, or refresh tokens are needed here.
import { createServer } from 'node:http';
import { createHash, randomBytes } from 'node:crypto';
import { pathToFileURL } from 'node:url';

const nonce=()=>randomBytes(32).toString('hex');
const valid=s=>typeof s==='string' && /^[a-f0-9]{64}$/.test(s);

export function createBroker({origin,key,secret,exchange=fetch,now=Date.now}){
  if(!key||!secret||!/^https:\/\/[a-z0-9.-]+$/.test(origin)||new URL(origin).origin!==origin)
    throw Error('Configure BAIDU_ORIGIN, BAIDU_APP_KEY and BAIDU_SECRET_KEY');
  const redirect=origin+'/callback', states=new Map(), tickets=new Map();
  const sweep=()=>{
    for(const map of [states,tickets])
      for(const [id,item] of map)if(item.until<=now())map.delete(id);
  };
  const timer=setInterval(sweep,60000).unref();
  return createServer(async(req,res)=>{
    res.setHeader('Cache-Control','no-store');
    res.setHeader('Referrer-Policy','no-referrer');
    res.setHeader('Content-Security-Policy',"default-src 'none'; base-uri 'none'; frame-ancestors 'none'");
    res.setHeader('X-Content-Type-Options','nosniff');
    const send=(status,body='授权未完成，请返回 Photo Desk 重试。',type='text/plain')=>{
      res.writeHead(status,{'Content-Type':type+'; charset=utf-8'});
      res.end(body);
    };
    try{
      const {pathname,searchParams:q}=new URL(req.url,origin);
      if(req.method==='GET'&&pathname==='/authorize'){
        const challenge=q.get('challenge');
        if(!valid(challenge))return send(400);
        if(states.size+tickets.size>=2048)return send(429);
        const state=nonce(), browser=nonce();
        states.set(state,{challenge,browser,until:now()+600000});
        const url=new URL('https://pan.baidu.com/union/oauth/authorize');
        url.search=new URLSearchParams({authorization_type:'directory',client_id:key,redirect_uri:redirect,
          response_type:'code',scope:'basic,netdisk',state});
        res.setHeader('Set-Cookie','__Host-pd='+browser+'; Max-Age=600; Path=/; Secure; HttpOnly; SameSite=Lax');
        res.setHeader('Location',url.href);
        return send(302,'');
      }
      if(req.method==='GET'&&pathname==='/callback'){
        const state=q.get('state'), item=states.get(state), code=q.get('code');
        if(!item||q.getAll('state').length!==1||item.until<=now()||
            !(req.headers.cookie||'').split(/;\s*/).includes('__Host-pd='+item.browser))return send(400);
        states.delete(state);
        if(!code||q.has('error')||code.length>4096||q.getAll('code').length!==1)return send(400);
        const ticket=nonce();
        tickets.set(ticket,{state,code,challenge:item.challenge,until:now()+120000});
        // Explicit tap works with browsers that prevent automatic external intents.
        const link='photodesk-baidu://oauth/return?ticket='+ticket+'&amp;challenge='+item.challenge;
        return send(200,'<!doctype html><html lang="zh-CN"><meta name="viewport" content="width=device-width,initial-scale=1">'+
          '<title>Photo Desk</title><h2>百度网盘授权完成</h2><p>请在两分钟内返回应用。</p><a href="'+link+'">返回 Photo Desk</a></html>','text/html');
      }
      if(req.method==='POST'&&pathname==='/redeem'&&req.headers['content-type']==='application/json'){
        const length=Number(req.headers['content-length']);
        if(!Number.isInteger(length)||length<1||length>512)return send(400);
        let body='';
        for await(const part of req)body+=part;
        const {ticket,verifier}=JSON.parse(body);
        const item=tickets.get(ticket);
        if(!item||item.until<=now()||!valid(verifier)||
            createHash('sha256').update(verifier).digest('hex')!==item.challenge)return send(400);
        tickets.delete(ticket); // consume before yielding, even on exchange failure
        const url=new URL('https://pan.baidu.com/xpan/oauth/get');
        url.search=new URLSearchParams({method:'token',client_id:key,client_secret:secret,redirect_uri:redirect,
          code:item.code,state:item.state});
        const result=await exchange(url,{redirect:'error',signal:AbortSignal.timeout(12000)});
        if(!result.ok)return send(502);
        const reply=await result.json();
        const {access_token,expires_in,authorized_paths,redirect_uri}=reply.data??reply;
        if(redirect_uri){
          const returned=new URL(redirect_uri);
          if(returned.origin+returned.pathname!==redirect||returned.username||returned.password||returned.hash||
             returned.searchParams.getAll('state').length!==1||returned.searchParams.get('state')!==item.state)return send(502);
        }
        if(reply.error||Number(reply.errno||0)!==0||typeof access_token!=='string'||!access_token.trim()||
           !Number.isSafeInteger(expires_in)||expires_in<=0||!Array.isArray(authorized_paths)||!authorized_paths.length||
           authorized_paths.some(p=>typeof p!=='string'||!p.startsWith('/')))return send(502);
        return send(200,JSON.stringify({access_token,expires_in,authorized_paths}),'application/json');
      }
      send(404);
    }catch{send(400)}
  }).on('close',()=>clearInterval(timer));
}

if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const {BAIDU_ORIGIN:origin,BAIDU_APP_KEY:key,BAIDU_SECRET_KEY:secret,PORT}=process.env;
  createBroker({origin,key,secret}).listen(Number(PORT||8787),'127.0.0.1');
}
