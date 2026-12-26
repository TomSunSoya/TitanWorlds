// No browser, renderer, event simulation, network, local storage or game needed.
// Exercise the actual reducer and render functions embedded in the proposal.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const file = path.resolve(__dirname, '../../docs/architecture/galaxy-upgrade-walkthrough.html');
const text = fs.readFileSync(file,'utf8');
const parts = Object.fromEntries([...text.matchAll(/<script id="(\w+)">([\s\S]*?)<\/script>/g)].map(m=>[m[1],m[2]]));
const box = vm.createContext(Object.create(null), {codeGeneration:{strings:false,wasm:false}});
const [U,V] = vm.runInContext(parts.model+'\n'+parts.views+'\n;[UpgradeStudy,StudyViews]',box,{timeout:3000});
const json = v => JSON.parse(JSON.stringify(v));
const run = (s,...steps) => {
  for (const step of steps) typeof step==='string'?U.send(s,step):U.send(s,step[0],step[1]);
  return s;
};
const design = () => run(U.init(),'edit','moon',['mode',1]);
const reviewed = () => {
  const s=run(design(),'compare');
  return run(s,['result',U.fingerprint(s)]);
};
const writing=()=>run(reviewed(),'create','yes');
function markup(s){
  const view=V.render(s),all=view.markup+view.modal;
  assert.doesNotMatch(all,/undefined|\bNaN\b|[`]|\$\{/);
  assert.equal((all.match(/aria-current="step"/g)||[]).length,1);
  assert.equal((all.match(/<button /g)||[]).length,(all.match(/<\/button>/g)||[]).length);
  assert.equal(Boolean(view.modal),Boolean(s.modal));
  if(s.modal) assert.match(view.modal,/id="dialog-title"/);
  return all;
}

test('Standalone study stays offline and the interaction adapter compiles',()=>{
  assert.deepEqual(Object.keys(parts),['model','views','interaction']);
  assert.doesNotMatch(text,/https?:|localStorage|sessionStorage|XMLHttpRequest|\bfetch\s*\(|WebSocket|<input[^>]*type="file"|clipboard|<script[^>]+src=/i);
  assert.match(text,/connect-src 'none'/);
  new vm.Script(parts.interaction);
  for(const m of parts.interaction.matchAll(/getElementById\('([^']+)'\)/g))
    assert.ok(text.includes('id="'+m[1]+'"'));
});

test('Read-only navigation, search escaping and status counts',()=>{
  const s=U.init();
  assert.deepEqual(U.classes.map(k=>U.hosts.filter(h=>U.kind(s,h.id)===k).length).join(','),'5,3,8,3,1');
  const baseline=JSON.stringify(s.plan);
  for(const h of U.hosts){
    run(s,['pick',h.id]);
    assert.ok(markup(s).includes(h.n[0]));
    if(!U.eligible(s,h.id)) {run(s,'edit');assert.equal(s.screen,2);}
  }
  run(s,['query','"><script>bad</script>']);
  assert.doesNotMatch(markup(s),/<script>/);
  assert.equal(JSON.stringify(s.plan),baseline);
  assert.equal(s.past.length,0);
  run(s,'compare');assert.equal(s.screen,2);
});

test('Slot identity, missing pair, zero eligible hosts, switch confirmation',()=>{
  const s=run(U.init(),'source',['slot',2],'analyze');
  assert.equal(s.screen,1);assert.match(markup(s),/缺少与此进度/);
  run(s,['slot',1],'analyze');
  assert.equal(s.slot,1);assert.equal(U.hosts.some(h=>U.eligible(s,h.id)),false);
  assert.match(markup(s),/没有可升级星系/);
  const w=run(design(),'source',['slot',1],'analyze');
  assert.equal(w.modal.type,'source');run(w,'dismiss','back');
  assert.equal(w.slot,0);assert.equal(U.effects(w).rows.length,2);
  run(w,'source',['slot',1],'analyze','yes');
  assert.equal(w.slot,1);assert.equal(w.past.length,0);assert.equal(U.changed(w).length,0);
});

test('Node identity, invalid parent, one-step undo/redo, rejection of stale preview',()=>{
  const s=run(design(),'move',['parent','I'],'yes');
  assert.equal(U.get(s).moon.parent,'III');assert.equal(s.modal.type,'move');
  assert.match(markup(s),/卫星 2× 大于母体/);
  run(s,['parent','IV'],'yes');assert.equal(U.get(s).moon.parent,'IV');
  run(s,'undo');assert.equal(U.get(s).moon.parent,'III');assert.equal(s.key,'m');
  assert.equal(U.mode(U.get(s),15,'m',3),1);
  run(s,'redo','compare');const a=U.fingerprint(s);
  run(s,'back','undo','compare');const b=U.fingerprint(s);
  run(s,'back','redo','compare');const c=U.fingerprint(s);
  run(s,['result',b],['result',a],'create');
  assert.equal(U.valid(s),false);assert.equal(s.modal,null);
  run(s,['result',c]);assert.ok(U.valid(s));assert.match(markup(s),/IV-1/);
  run(s,'expired','create');assert.equal(U.valid(s),false);assert.equal(s.modal,null);
  run(s,'source','yes');assert.equal(U.changed(s).length,0);
});

test('Occupied system and reverse transit links',()=>{
  const s=run(U.init(),['pick',17],'edit','moon');
  assert.equal(U.get(s).moon,null);
  assert.match(markup(s),/2 个占用 · 保留 8 条/);
  run(s,['mode',1]);assert.equal(U.delta(s,17).length,1);
  run(s,'scope',['pick',7],'edit');assert.equal(s.screen,2);assert.match(markup(s),/#12/);
  run(s,['pick',12],'edit');assert.equal(s.screen,2);assert.match(markup(s),/#7/);
  for (const h of [1,3,8,9,11,13,14,16])assert.ok(!U.eligible(s,h));
});

test('Batch predicts scope without changing other settings, respects locks and is reversible',()=>{
  const s=run(U.init(),['pick',2],'lock',['pick',15],'batch',['range','all']);
  const estimate=U.batch(s,s.modal.ids);
  assert.equal(estimate.include.length,12);
  assert.deepEqual(json(estimate.skip),{host:13,planned:0,giant:14,manual:1,locked:1});
  assert.match(markup(s),/12 颗天体/);
  run(s,'dismiss');assert.equal(U.changed(s).length,0);
  run(s,'batch',['range','all'],'yes');
  const edits=U.effects(s);
  assert.equal(edits.rows.length,12);
  assert.ok(edits.rows.every(r=>r.attr==='ore'&&r.ore===6&&r.from===0&&r.to===2&&!U.gas(r.k)));
  assert.deepEqual(json(edits.rows.map(r=>[r.id,r.k])),json(estimate.include));
  run(s,'undo');assert.equal(U.changed(s).length,0);assert.equal(U.kind(s,2),'protected');
  run(s,'redo','batch',['range','all'],'yes');assert.equal(s.modal.type,'batch');
  assert.equal(U.batch(s,s.modal.ids).include.length,0);
});

test('Cancel before commit, disk retry, interrupt, restart and explicitly retain',()=>{
  const s=writing();
  run(s,'cancel','yes');assert.equal(s.screen,2);assert.equal(U.effects(s).rows.length,2);
  const w=run(writing(),'disk','retry');assert.equal(w.phase,'checking');
  run(w,['result',U.fingerprint(w)],'create','yes','advance','cancel');
  assert.equal(w.phase,'committing');assert.equal(w.modal,null);
  run(w,'interrupt','recover','retain');assert.equal(w.phase,'pending');
  run(w,'restart','retain');assert.equal(w.phase,'cold');
  run(w,'advance');assert.equal(w.phase,'verified');
  run(w,'retain');assert.equal(w.phase,'done');
});

test('Missing receipt and mismatched fog cannot activate the copy',()=>{
  for(const steps of [['receipt'],['restart','mismatch']]){
    const s=run(writing(),'advance','advance',...steps);
    run(s,'retain','advance','restart','create','retry','yes','esc');
    assert.equal(s.phase,steps.at(-1));assert.doesNotMatch(markup(s),/data-cmd="retain"/);
    run(s,'original','yes');assert.equal(s.screen,2);assert.equal(s.note,'isolated');
  }
});

test('Both languages and layouts render all chapters and dialogs from stable state',()=>{
  const states=[
    U.init(),run(U.init(),'source'),run(U.init(),'batch',['range','all']),
    run(U.init(),['pick',17],'edit'),run(design(),'move'),run(design(),'discard'),
    run(design(),'compare'),reviewed(),run(reviewed(),'create'),run(reviewed(),'expired'),
    writing(),run(writing(),'cancel'),run(writing(),'disk'),run(writing(),'advance'),
    run(writing(),'advance','interrupt'),run(writing(),'advance','advance'),
    run(writing(),'advance','advance','receipt'),run(writing(),'advance','advance','restart'),
    run(writing(),'advance','advance','restart','mismatch'),run(writing(),'advance','advance','restart','advance'),
    run(writing(),'advance','advance','restart','advance','retain')
  ];
  for(const state of states){
    for(const zh of [true,false])for(const compact of [true,false]){
      state.zh=zh;state.compact=compact;
      const before=JSON.stringify(state);
      assert.ok(markup(state).includes(zh?'银河升级':'Galaxy upgrade'));
      assert.equal(JSON.stringify(state),before);
    }
  }
});

test('At most 30 history entries, no history on read-only actions or idempotent edits',()=>{
  const s=run(U.init(),'edit');
  for(let i=0;i<35;i++)run(s,['mode',1+i%2]);
  assert.equal(s.past.length,30);
  const version=s.version;
  run(s,['mode',1],'language','compact',['select','I'],['select','III']);
  assert.equal(s.version,version);assert.equal(s.past.length,30);
});

test('Diagram center coordinates leave room for 44-unit star targets at the compact design floor',()=>{
  for(const a of U.hosts)for(const b of U.hosts) {
    if(a.id>=b.id)continue;
    const dx=Math.abs(a.pos[0]-b.pos[0])*2.82,dy=Math.abs(a.pos[1]-b.pos[1])*2.95;
    assert.ok(dx>=44||dy>=44,'Overlapping targets '+a.id+' / '+b.id);
  }
  const s=run(U.init(),['pick',12]);
  assert.match(markup(s),/M56 65L47 28/);
  assert.deepEqual(json(U.hosts[11].pos),[56,65]);
  assert.deepEqual(json(U.hosts[6].pos),[47,28]);
});

test('Before and after preserve the original parent baseline and locate the same new moon',()=>{
  const s=reviewed();
  const output=markup(s);
  assert.match(output,/原档 · 4 颗/);
  assert.match(output,/副本 · 5 颗/);
  assert.match(output,/newMoon">\+ III-1/);
  run(s,['fix',15]);
  assert.equal(s.key,'m');
  run(s,'move',['parent','IV'],'yes','compare',['result',U.fingerprint(s)]);
  // Generate a current response only after the new request exists.
  run(s,['result',U.fingerprint(s)]);
  assert.ok(U.valid(s));
  assert.match(markup(s),/newMoon">\+ IV-1/);
  assert.doesNotMatch(markup(s),/newMoon">\+ III-1/);
});
