/* Portable profiles for independent (v11) and ordered (v12) natural layouts. */
window.TWProfileJson = (() => {
  "use strict";
  const profileSchema = "titanworlds-user-profile";
  const baseLayout = {schema:"titanworlds-p2-profile",layoutVersion:1,generatorVersion:"titanworlds-gen-4",name:"default"};
  const companion = {...baseLayout,schemaVersion:2,bodiesPerSystem:14,gasGiantsPerSystem:1,moonsPerSystem:5,maxMoonsPerParent:3,terrestrialSizeSteps:2,giantSizeSteps:2};
  const special = ["WhiteDwarf","BlueGiant","RedGiant","NeutronStar","BlackHole"];
  const spectral = ["Vanilla","M","K","G","F","A","B","O"];
  const counted = ["primaries","giants","moons"];
  const sized = ["rockySizes","giantSizes"];
  const check = (value, code="invalid") => {if (!value) throw new Error(code);};
  function encodeLayout(layout,ordered) {
    check(!layout.rockyCapacityRange&&!layout.giantCapacityRange,"simulation");
    const p={version:ordered?"titanworlds-planetary-layout-3":"titanworlds-planetary-layout-2"};
    for(const k of counted) p[k]={minimum:layout[k].min,maximum:layout[k].max,weights:[...layout[k].weights]};
    for(const k of sized) p[k]={minimum:2,maximum:10,weights:[...layout[k]]};
    for(const k of ["rocky","giant"]) p[k+"Moons"]={capacity:layout[k+"Capacity"],affinity:layout[k+"Affinity"]};
    return {...baseLayout,schemaVersion:4,planetaryLayout:p};
  }
  function encode(d,mode) {
    check(!d.rogue,"rogue");
    const ordered=d.orderParentSizes !== false;
    const result={schema:profileSchema,schemaVersion:ordered?12:11,mode:mode.toLowerCase(),expanded:d.preset!=="VanillaEquivalent",
      seed:d.seed,starCount:d.stars,astrophysicalRules:d.astro,layout:encodeLayout(d.layout,ordered)};
    if(mode==="Master"){
      const stars=d.members.map((kind,i)=>{
        const s={id:i+1,massWeight:1,spectrum:special.includes(kind)?"Vanilla":kind,layout:i?{...companion}:encodeLayout(d.birth,ordered)};
        if(d.multiplicity>1)s.stellarType=special.includes(kind)?kind:"Vanilla";
        return s;
      });
      const orbits=d.groups.map(o=>({id:o.id,leftId:o.leftId,rightId:o.rightId,separationAu:o.separation,
        periodMultiplier:o.period,inclinationDegrees:o.inclination,phaseDegrees:o.phase}));
      result.master={stars,orbits,galactic:true,autoFitOrbits:d.autoFit};
      if(stars.length>1)result.master.central=true;
    }
    return result;
  }
  function decodeLayout(source,ordered) {
    const p=source.planetaryLayout,result={};
    check(p?.version===(ordered?"titanworlds-planetary-layout-3":"titanworlds-planetary-layout-2"),"unsupported");
    for(const k of counted){
      const q=p[k];check(Array.isArray(q.weights)&&q.weights.length<=32);
      result[k]={min:q.minimum,max:q.maximum,weights:q.weights.slice()};
    }
    for(const k of sized){
      const q=p[k];check(Object.keys(q).length===3&&Number.isInteger(q.minimum)&&Number.isInteger(q.maximum)&&q.minimum>=2&&q.maximum<=10&&q.maximum>=q.minimum&&Array.isArray(q.weights)&&q.weights.length===q.maximum-q.minimum+1&&q.weights.every(Number.isInteger));
      result[k]=Array.from({length:9},(_,i)=>q.weights[i+2-q.minimum]??0);
    }
    for(const k of ["rocky","giant"]){
      result[k+"Capacity"]=p[k+"Moons"].capacity;
      result[k+"Affinity"]=p[k+"Moons"].affinity;
    }
    return result;
  }
  // Reject any native fields that this editor cannot preserve through another export.
  function same(a,b) {
    if(a===b)return true;
    if(a===null||b===null||typeof a!=="object"||typeof b!=="object")return false;
    const keys=Object.keys(a);
    return keys.length===Object.keys(b).length&&keys.every(k=>Object.hasOwn(b,k)&&same(a[k],b[k]));
  }
  function decode(raw,make,template,validate) {
    check(raw.length<=16384);
    const doc=JSON.parse(raw.trim().replace(/^\uFEFF/,""));
    check(doc?.schema===profileSchema);
    check([11,12].includes(doc.schemaVersion),Number.isInteger(doc.schemaVersion)&&doc.schemaVersion<11?"legacy":"unsupported");
    const ordered=doc.schemaVersion===12;
    const mode={simple:"Simple",expert:"Expert",master:"Master"}[doc.mode];
    check(mode&&typeof doc.expanded==="boolean"&&typeof doc.astrophysicalRules==="boolean");
    const d=make(mode==="Master"?"Master":doc.expanded?"LargeWorlds":"VanillaEquivalent",doc.seed,doc.starCount,ordered);
    Object.assign(d.layout,decodeLayout(doc.layout,ordered));d.astro=doc.astrophysicalRules;
    if(mode==="Master"){
      const m=doc.master;check(doc.expanded&&Array.isArray(m?.stars)&&m.stars.length>=1&&m.stars.length<=4);
      Object.assign(d,template(m.stars.length));
      check(Array.isArray(m.orbits)&&m.orbits.length===d.groups.length);
      d.autoFit=m.autoFitOrbits;check(typeof d.autoFit==="boolean");
      Object.assign(d.birth,decodeLayout(m.stars[0].layout,ordered));
      d.members=m.stars.map((s,i)=>{
        const kind=s.stellarType&&s.stellarType!=="Vanilla"?s.stellarType:s.spectrum;
        check([...special,...spectral].includes(kind)&&(!i?kind==="Vanilla":true));return kind;
      });
      d.groups=d.groups.map((base,i)=>{
        const o=m.orbits[i];check(o.id===base.id&&o.leftId===base.leftId&&o.rightId===base.rightId);
        return {...base,separation:o.separationAu,period:o.periodMultiplier,inclination:o.inclinationDegrees,phase:o.phaseDegrees};
      });
    }
    check(!validate(d));
    // Native exports can trim leading and trailing zero size weights. Normalize those ranges before comparison.
    const canonical=encode(d,mode);
    for(const [layout,expected] of [[doc.layout,canonical.layout],...(mode==="Master"?[[doc.master.stars[0].layout,canonical.master.stars[0].layout]]:[])]){
      for(const key of sized)layout.planetaryLayout[key]=expected.planetaryLayout[key];
    }
    check(same(doc,canonical),"unsupported");
    return {draft:d,mode};
  }
  return {encode,decode};
})();
