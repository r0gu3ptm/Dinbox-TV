const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const source = fs.readFileSync(process.argv[2], 'utf8');
const main = "https://portal.cri007.pro";
const other = "https://portal.dinbox.tv";
const path = '/api/tvmiddleware/api/portal/settings/list/';
const sample = path+'?brand=&device=browser&model=Other&authkey=&lang=en&keep=a+b%2B%3D';
const previous = path+'?brand=Signal%20TV&device=browser&model=Signal%20TV%20for%20Windows&authkey=&lang=en&keep=a+b%2B%3D';
const labels = previous.replace('brand=Signal%20TV','brand=Dinbox').replace('model=Signal%20TV%20for%20Windows','model=Windows%20PC');
const expected = labels.replace('device=browser','device=android_stb_Windows%20PC');
const general = labels.replace('device=browser','device=android_stb');
function portal(origin, template='/templates/test/index.html', child=false) {
    const location = new URL(template, origin);
    const window = {};
    window.top = child ? {} : window;
    class XMLHttpRequest {
        addEventListener(type, fn) { this.callback = fn; }
        removeEventListener(type, fn) { if (this.callback === fn) this.callback = undefined; }
        complete(status,body) {
            this.readyState = 4;
            this.status = status;
            this.responseText = body;
            this.callback?.();
        }
        open(method,url,async) { assert.equal(arguments.length,3); assert.equal(async,true); return url; }
    }
    const policies = [];
    const document = {
        baseURI:location.href, head:{appendChild:meta=>policies.push(meta)},
        createElement(tag) { assert.equal(tag,'meta'); return {}; },
        addEventListener(type,fn) { assert.equal(type,'DOMContentLoaded'); fn(); }
    };
    vm.runInNewContext(source, { location, document, URL, window, XMLHttpRequest });
    const xhr = new XMLHttpRequest();
    return { window, policies, send:(url,method='GET')=>xhr.open(method,url,true), complete:(...args)=>xhr.complete(...args),
        nextRequest:(url)=>new XMLHttpRequest().open('GET',url,true) };
}
for(const origin of [main,other]) {
    const {window,send,complete,nextRequest,policies} = portal(origin);
    assert.deepEqual(policies,[{httpEquiv:'Content-Security-Policy',content:'upgrade-insecure-requests'}]);
    const getDeviceKind = () => '';
    const request = format => [format, window.App.device.getDeviceKind()];
    window.App = {device:{getDeviceKind},data:{request,requestVideoList(fail) {
        if (fail) throw Error('test');
        return this.request(window.App.device.getDeviceKind()===''?'xmlstring':'xml');
    }}};
    send('/unrelated');
    assert.deepEqual(window.App.data.requestVideoList(),['xml','']);
    assert.throws(()=>window.App.data.requestVideoList(true),/test/);
    assert.equal(window.App.device.getDeviceKind,getDeviceKind);
    assert.equal(window.App.data.request,request);
    assert.equal(window.SignalTV.getDeviceInfo().platform,'Windows');
    assert.ok(Object.isFrozen(window.SignalTV.getDeviceInfo()));
    const withId = url => url.replace('?','?device_uid=00%3A11%3A22%3A33%3A44%3A55&');
    const savedId = url => url.replace('?','?device_uid=0123456789abcdef&');
    assert.equal(send(withId(sample)),savedId(expected));
    complete(200, '{"error":2}');
    assert.equal(send(withId(sample)),savedId(general));
    complete(200, '{"error":0}');
    assert.equal(send(withId(sample)+'&device_uid=duplicate'),withId(expected)+'&device_uid=duplicate');
    assert.equal(send(sample),expected);
    complete(200, '{"error":2}');
    assert.equal(send('/unrelated'),'/unrelated');
    assert.equal(send(sample),general);
    complete(200, '{"error":0}');
    assert.equal(send(expected),expected);
    complete(200, '{"error":"2"}');
    assert.equal(nextRequest(sample),general);
    assert.equal(nextRequest(sample),expected);
    assert.equal(send(sample),expected);
    const signIn = sample.replace('portal/settings/list/', 'login/');
    assert.equal(send(signIn), signIn);
    assert.equal(send(withId(signIn)),savedId(signIn));
    const login = '/api/tvmiddleware/api/login';
    const prefix = '?abonement=test&password=a+b%26%2f%3D?device_uid=fake&brand=&device=browser&model=Other&';
    const raw = login + prefix + 'device_uid=old&authkey=&lang=en';
    const updated = login + prefix + 'device_uid=0123456789abcdef&authkey=&lang=en';
    assert.equal(send(origin+raw),origin+updated);
    assert.equal(send(updated),updated);
    assert.equal(send(login+'/?keep=%26&device_uid='),login+'/?keep=%26&device_uid=0123456789abcdef');
    assert.equal(send(raw,'POST'),raw);
    for (const route of ['account/status','application/list','channel/list','v2/channel/list','channel/list/programs']) {
        const feed = '/api/tvmiddleware/api/' + route;
        const params = '?authkey=example%2f%2B&a=a+b&device=browser&lang=en&offset=10';
        const id = 'device_uid=0123456789abcdef';
        assert.equal(send(withId(feed+params)), savedId(feed+params));
        assert.equal(send(origin+feed+'/'+params+'&device_uid=old&end=123'),
            origin+feed+'/'+params+'&'+id+'&end=123');
        assert.equal(send(feed+params+'&device_uid='),feed+params+'&'+id);
        assert.equal(send(feed+params),feed+params+'&'+id);
        assert.equal(send(feed+params+'&'),feed+params+'&'+id);
        assert.equal(send(feed+params+'?'),feed+params+'?&'+id);
        assert.equal(send(feed),feed+'?'+id);
        assert.equal(send(feed+'?'),feed+'?'+id);
        assert.equal(send(feed+params,'POST'),feed+params);
        assert.equal(send(withId(feed+params),'POST'),withId(feed+params));
        for (const url of [feed+'/other'+params,feed+params+'#fragment',feed+params+'&password=test',
              feed+params+'&abonement=test',feed+params+'&device_uid=one&device_uid=two',
              (origin===main?other:main)+feed+params,'https://example.invalid'+feed+params,
              'http://portal.dinbox.tv'+feed+params,'https://user@'+new URL(origin).host+feed+params])
            assert.equal(send(url),url);
    }
    for (const route of ['account/list','account/status/update','application/weather_data','application/listing','profile/list']) {
        const unrelated = '/api/tvmiddleware/api/'+route+'/?device_uid=existing&lang=en';
        assert.equal(send(unrelated),unrelated);
    }
    for (const url of [raw+'&device_uid=second',raw+'&device%5Fuid=second',raw+'#fragment',
          raw.replace('login?', 'login/other?'),raw.replace('login?', 'channel/list/?'),
          (origin===main?other:main)+raw, 'https://example.invalid'+raw, 'http://portal.dinbox.tv'+raw])
        assert.equal(send(url),url);
    assert.equal(send(withId(signIn)),savedId(signIn));
    complete(200, '{"error":2}');
    assert.equal(send(sample),expected);
    complete(200, '{"error":2}');
    assert.equal(send(raw),updated);
    complete(200, '{"error":0}');
    assert.equal(send(sample),general);
    for (const [code, body] of [[200,'{"error":0}'],[533,''],[403,'{"error":2}'],[200,'not JSON']]) {
        assert.equal(send(sample), expected);
        complete(code, body);
        assert.equal(send(sample), expected);
    }
    assert.equal(send(previous),expected);
    assert.equal(send(origin+sample),origin+expected);
    assert.equal(send(expected),expected);
    assert.equal(send(sample,'POST'),sample);
    for (const url of [sample.replace('settings/list/','settings/list/subpath/'),
          sample+'&model=other', sample+'&brand=other',
          sample+'&device=second',sample+'&authkey=example',sample+'&password=example',sample+'&abonement=example',
          sample.replace('authkey=', 'authkey=example'), (origin===main?other:main)+sample, 'https://example.invalid'+sample])
        {
            assert.equal(send(url),url);
            assert.equal(send(withId(url)),withId(url));
        }
    assert.equal(send(withId(sample),'POST'),withId(sample));
}
for (const v of [portal(main,'/'), portal(main,'/templates/index.html',true), portal('https://example.invalid'), portal('http://portal.dinbox.tv')]) {
    assert.equal(v.window.SignalTV, undefined);
    assert.equal(v.policies.length, 0);
    assert.equal(v.send(sample),sample);
}
console.log('PASS settings, HTTP errors, both portals, login, account status, application list, channel lists, guide and unchanged unrelated fields');
