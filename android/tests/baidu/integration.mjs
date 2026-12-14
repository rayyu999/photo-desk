import { createBroker } from '../../oauth/baidu.mjs';
import { once } from 'node:events';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';

const broker=createBroker({origin:'https://login.example.org',key:'sample',secret:'test-only',
  exchange:async url=>{
    assert.equal(url.searchParams.get('code'),'sample');
    const redirect_uri=url.searchParams.get('redirect_uri')+'?state='+url.searchParams.get('state');
    return Response.json({access_token:'token+&',expires_in:300,authorized_paths:['/照片'],redirect_uri});
  }});
broker.listen(0,'127.0.0.1');
await once(broker,'listening');
try{
  const client=spawn('java',['-ea','-cp',process.argv[2],'io.github.rayyu999.photodesk.Protocol',String(broker.address().port)],{stdio:'inherit'});
  const [code]=await once(client,'exit');
  assert.equal(code,0);
}finally{broker.close()}
