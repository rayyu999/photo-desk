import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { once } from 'node:events';
import { createBroker } from './baidu.mjs';

const verifier='a'.repeat(64);
const challenge=createHash('sha256').update(verifier).digest('hex');
async function fixture(t, payload={access_token:'sample token',refresh_token:'not for phone',expires_in:3600,authorized_paths:['/测试']}){
  let time=0;
  const upstream=[];
  const server=createBroker({origin:'https://login.example.org',key:'public',secret:'server-only',
    now:()=>time, exchange:async(url,opts)=>{
      upstream.push(url);
      assert.equal(opts.redirect,'error');
      return Response.json({errno:0,data:payload});
    }});
  server.listen(0,'127.0.0.1');
  await once(server,'listening');
  t.after(()=>server.close());
  const request=(path,options)=>fetch('http://127.0.0.1:'+server.address().port+path,{redirect:'manual',...options});
  const start=await request('/authorize?challenge='+challenge);
  const login=new URL(start.headers.get('location'));
  const cookie=start.headers.get('set-cookie').split(';')[0];
  const state=login.searchParams.get('state');
  const callback=(query, browser=cookie)=>request('/callback?state='+state+'&'+query,{headers:{cookie:browser}});
  const redeem=(ticket,proof=verifier)=>request('/redeem',{method:'POST',headers:{'Content-Type':'application/json'},
    body:JSON.stringify({ticket,verifier:proof})});
  return {login,callback,redeem,upstream,request,advance:()=>time+=610000};
}
test('real local HTTP flow with simulated Baidu, no SK in browser or refresh token on device',async t=>{
  const {login,callback,redeem,upstream}=await fixture(t);
  assert.equal(login.origin+login.pathname,'https://pan.baidu.com/union/oauth/authorize');
  assert.equal(login.searchParams.get('authorization_type'),'directory');
  assert.equal(login.searchParams.get('redirect_uri'),'https://login.example.org/callback');
  assert.ok(!login.href.includes('server-only'));
  assert.equal((await callback('code=private','')).status,400);
  const response=await callback('code=private');
  assert.equal(response.headers.get('cache-control'),'no-store');
  const html=await response.text();
  assert.ok(!/private|server-only|sample token/.test(html));
  const ticket=html.match(/photodesk-baidu:\/\/oauth\/return\?ticket=([a-f0-9]{64})/)[1];
  assert.equal((await callback('code=private')).status,400);
  assert.equal((await redeem(ticket,'b'.repeat(64))).status,400);
  assert.equal(upstream.length,0);
  const answers=await Promise.all([redeem(ticket),redeem(ticket)]);
  assert.deepEqual(answers.map(r=>r.status).sort(),[200,400]);
  assert.deepEqual(await answers.find(r=>r.ok).json(),{access_token:'sample token',expires_in:3600,authorized_paths:['/测试']});
  assert.equal(upstream.length,1);
  const url=upstream[0];
  assert.equal(url.origin+url.pathname,'https://pan.baidu.com/xpan/oauth/get');
  assert.equal(url.searchParams.get('state'),login.searchParams.get('state'));
  assert.equal(url.searchParams.get('code'),'private');
  assert.equal(url.searchParams.get('client_secret'),'server-only');
});
test('invalid challenge, expired state, permissions denied, no upstream calls',async t=>{
  const {request,callback,upstream}=await fixture(t);
  assert.equal((await request('/authorize?challenge=bad')).status,400);
  assert.equal((await callback('error=access_denied')).status,400);
  assert.equal((await callback('code=replay')).status,400);
  const other=await fixture(t);
  other.advance();
  assert.equal((await other.callback('code=expired')).status,400);
  assert.equal(upstream.length+other.upstream.length,0);
});
test('the token response cannot substitute a different callback',async t=>{
  const {callback,redeem}=await fixture(t,{access_token:'hidden',expires_in:3600,
    authorized_paths:['/'],redirect_uri:'https://other.example.org/callback?state=invalid'});
  const html=await (await callback('code=sample')).text();
  const reply=await redeem(html.match(/ticket=([a-f0-9]{64})/)[1]);
  assert.equal(reply.status,502);
  assert.ok(!(await reply.text()).includes('hidden'));
});
test('expired tickets and empty directory grants fail closed',async t=>{
  for(const expired of [false,true]){
    const {callback,advance,redeem,upstream}=await fixture(t,{access_token:'hidden',expires_in:600,authorized_paths:[]});
    const html=await (await callback('code=sample')).text();
    if(expired)advance();
    const response=await redeem(html.match(/ticket=([a-f0-9]{64})/)[1]);
    assert.ok(!response.ok);
    assert.ok(!(await response.text()).includes('hidden'));
    assert.equal(upstream.length,expired?0:1);
  }
});
