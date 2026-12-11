/* Offline illustration for parameter combinations outside the exported DSP captures. */
window.TWSimulate = (() => {
  "use strict";
  const copy = value => JSON.parse(JSON.stringify(value));
  const sum = values => values.reduce((total, value) => total + value, 0);
  const rad = Math.PI / 180;
  const au = 40000;
  const round = (value, places) => Number(value.toFixed(places));

  function random(seed) {
    let state = seed >>> 0;
    return () => {
      state = (state + 0x6D2B79F5) >>> 0;
      let value = Math.imul(state ^ (state >>> 15), state | 1);
      value ^= value + Math.imul(value ^ (value >>> 7), value | 61);
      return ((value ^ (value >>> 14)) >>> 0) / 4294967296;
    };
  }
  function choose(weights, fraction) {
    const total = sum(weights);
    if (!(total > 0)) throw new RangeError("Empty distribution");
    let pick = Math.min(total - 1, Math.floor(fraction * total));
    for (let i = 0; i < weights.length; i++) {
      pick -= weights[i];
      if (pick < 0) return i;
    }
    throw new RangeError("Invalid distribution");
  }
  const limits = {primaries:[1,16], giants:[0,16], moons:[0,31], rockyCapacityRange:[0,8], giantCapacityRange:[0,8]};
  function countValues(layout, field) {
    const {min,max,weights} = layout[field];
    const [low,high] = limits[field];
    if (!Number.isInteger(min) || !Number.isInteger(max) || min < low || max > high ||
        max < min || weights.length !== max-min+1 ||
        weights.some(weight => !Number.isInteger(weight) || weight < 0 || weight > 1000)) return [];
    return weights.map((weight, index) => ({value:min+index, weight})).filter(row => row.weight > 0);
  }
  function fits(primaries, giants, moons, rockyCapacity, giantCapacity, layout, birth) {
    if (giants > primaries || primaries + moons > 32) return false;
    if (birth && (!giants || giants === primaries || !moons || !giantCapacity)) return false;
    const rockyParents = primaries - giants - (birth && primaries === 2 ? 1 : 0);
    const rockySlots = (layout.rockyAffinity ?? 1) > 0 ? rockyParents * rockyCapacity : 0;
    const giantSlots = (layout.giantAffinity ?? 1) > 0 ? giants * giantCapacity : Number(birth);
    return moons <= rockySlots + giantSlots;
  }
  function capacityPlan(layout, birth) {
    function capacities(kind) {
      const key = kind+"Capacity";
      if (layout[key+"Range"]) return countValues(layout,key+"Range");
      const value = layout[key];
      return Number.isInteger(value) && value >= 0 && value <= 8 ? [{value,weight:1}] : [];
    }
    const rocks = capacities("rocky"), giants = capacities("giant");
    if (!rocks.length || !giants.length) return {pairs:[],rows:[]};
    const maxRock = rocks[rocks.length-1].value, maxGiant = giants[giants.length-1].value;
    const rows = [];
    const giantValues = countValues(layout, "giants");
    const moonValues = countValues(layout, "moons");
    for (const p of countValues(layout, "primaries")) {
      for (const g of giantValues) {
        for (const m of moonValues) {
          if (!fits(p.value,g.value,m.value,maxRock,maxGiant,layout,birth)) continue;
          rows.push({primaries:p.value, giants:g.value, moons:m.value, weight:p.weight*g.weight*m.weight});
        }
      }
    }
    // Only the browser review offers weighted parent caps. Keep one shared count table instead
    // of constructing up to 81 copies of every possible primary/giant/moon combination.
    const pairs = [];
    for (const r of rocks) for (const g of giants) {
      if (rows.some(row => fits(row.primaries,row.giants,row.moons,r.value,g.value,layout,birth))) {
        pairs.push({rocky:r.value,giant:g.value,weight:r.weight*g.weight});
      }
    }
    return {rows,pairs};
  }

  // Addressed streams mirror NaturalLayoutPlanner's count, orbit and independent radius draws.
  function layoutStream(seed, index, starSeed) {
    const mask = (1n << 64n) - 1n, salt = 0x54574e41544c4159n;
    function mix(word) {
      word = ((word ^ (word >> 30n)) * 0xbf58476d1ce4e5b9n) & mask;
      word = ((word ^ (word >> 27n)) * 0x94d049bb133111ebn) & mask;
      return word ^ (word >> 31n);
    }
    const state = mix(((BigInt(seed >>> 0) << 32n) | BigInt(starSeed >>> 0)) ^ salt) ^ mix(BigInt(index) + salt);
    return (stream, slot = 0) => Number(mix(state ^ ((BigInt(stream) << 32n) | BigInt(slot))) >> 11n) / 9007199254740992;
  }
  function orderParentAndMoonSizes(parents) {
    function swap(a,b) { [a.size,b.size] = [b.size,a.size]; }
    for (const p of parents) {
      if (p.gas) continue;
      let largest = p;
      for (const moon of p.moons) {
        if (!moon.birth && moon.size > largest.size) largest = moon;
      }
      if (largest !== p) swap(p,largest);
    }
    // Giant families and primary slots are both in native body-index order.
    const giants = parents.filter(p => p.gas);
    for (const giant of giants) {
      const radius = giant.size * 800;
      for (const moon of giant.moons) {
        if (moon.birth || moon.size * 200 <= radius) continue;
        let target = null;
        for (const other of giants) {
          if (other.size * 800 < moon.size * 200) continue;
          for (const candidate of other.moons) {
            if (!candidate.birth && candidate.size * 200 <= radius && (!target || candidate.size > target.size)) target = candidate;
          }
        }
        if (!target) {
          for (const p of parents) {
            if (!p.gas && p.size * 200 <= radius && (!target || p.size > target.size)) target = p;
          }
        }
        if (target) swap(moon,target);
      }
    }
  }
  function naturalBodies(layout, rows, draw, birth, ordered) {
    const counts = rows[choose(rows.map(row => row.weight), draw(1))];
    const parents = Array.from({length:counts.primaries}, (_, index) => ({orbit:index+1, gas:birth && index === 1, moons:[]}));
    for (let i = 0; i < counts.giants - Number(birth); i++) {
      const weights = parents.map(p => p.gas || (birth && p.orbit <= 2) ? 0 : p.orbit);
      parents[choose(weights, draw(2,i))].gas = true;
    }
    for (const p of parents) {
      p.size = 1 + choose(p.gas ? layout.giantSizes : layout.rockySizes, draw(3,p.orbit)) / 2;
    }
    if (birth) parents[1].moons.push({size:1,birth:true});
    for (let i = Number(birth); i < counts.moons; i++) {
      const weights = parents.map(p => {
        if (birth && parents.length === 2 && p.orbit === 1) return 0;
        const limit = p.gas ? layout.giantCapacity : layout.rockyCapacity;
        if (p.moons.length >= limit) return 0;
        const affinity = (p.gas ? layout.giantAffinity : layout.rockyAffinity) ?? 1;
        return affinity * p.size * (p.gas ? 800 : 200) * (p.gas && p.moons.length > 0 ? 2 : 1);
      });
      const p = parents[choose(weights, draw(4,i))];
      const moonSize = 1 + choose(layout.rockySizes, draw(5,(p.orbit << 8) | p.moons.length + 1)) / 2;
      p.moons.push({size:moonSize,birth:false});
    }
    if (ordered) orderParentAndMoonSizes(parents);
    return parents;
  }

  let themes;
  function themeSamples() {
    if (themes) return themes;
    themes = new Map();
    for (const snapshot of window.TITAN_WORLDS_SNAPSHOTS.snapshots) {
      for (const system of snapshot.systems) for (const b of system.bodies) {
        if (!themes.has(b.theme) || b.sizeMultiplier === 1 || !snapshot.astro) {
          const boost = snapshot.astro && !b.isGas ? 1 + .15*(b.sizeMultiplier-1) : 1;
          themes.set(b.theme, {row:b, wind:round(b.windStrength/boost, 2)});
        }
      }
    }
    return themes;
  }
  function sampleBody(size, gas, birth, astro, draw) {
    const candidates = [...themeSamples().values()].filter(({row,wind}) =>
      birth ? row.isBirth : row.isGas === gas && !row.isBirth && (!astro || gas || size < 3 || wind > 0));
    const {row,wind} = candidates[Math.floor(draw()*candidates.length)];
    return {id:0, parentId:0, isGas:gas, isMoon:false, isBirth:birth, sizeCategory:row.sizeCategory,
      sizeMultiplier:size, radius:(gas ? 800 : 200)*size, orbitIndex:0, orbitRadius:0,
      inclination:round((draw()-.5)*17,4), windStrength:round(wind*(astro && !gas ? 1+.15*(size-1) : 1),2),
      solarMultiplier:1, type:row.type, theme:row.theme, moonCount:0, resourceCount:row.resourceCount,
      commonVeinTypes:row.commonVeinTypes.slice(), themeRareTypes:row.themeRareTypes.slice(), gasItems:row.gasItems.slice(),
      rareVeins:[], evolutionVeins:[], rareVeinCount:0};
  }

  function fillBodies(plan, starId, astro, chart, draw) {
    const birth = starId === 1, rows = [], families = [];
    for (const p of plan) {
      const parent = sampleBody(p.size,p.gas,false,astro,draw);
      parent.orbitIndex = p.orbit;
      parent.moonCount = p.moons.length;
      const moons = p.moons.map((child, index) => {
        const moon = sampleBody(child.size,false,child.birth,astro,draw);
        moon.isMoon = true;
        moon.orbitIndex = index+1;
        return moon;
      });
      families.push({parent,moons});
    }
    let edge = chart ? chart.criticalAu : .13;
    for (const {parent,moons} of families) {
      let reach = parent.radius / au;
      for (const moon of moons) {
        const radius = moon.radius / au;
        moon.orbitRadius = reach + radius + .025 + .008*draw();
        reach = moon.orbitRadius + radius;
      }
      const nominal = .36 + .24*(parent.orbitIndex-1)**1.24;
      parent.orbitRadius = Math.max(nominal*(.94+.12*draw()), edge+reach+.025);
      edge = parent.orbitRadius + reach;
      parent.solarMultiplier = round(Math.max(.35, Math.min(2.6,1.1/Math.sqrt(parent.orbitRadius))),2);
      for (const moon of moons) moon.solarMultiplier = parent.solarMultiplier;
    }
    function append(parent, children) {
      for (const moon of children) {
        moon.parentId = parent.id;
        moon.id = starId*100 + rows.length+1;
        rows.push(moon);
      }
    }
    for (let i=0;i<families.length;i++) {
      const {parent,moons} = families[i];
      parent.id = starId*100 + rows.length+1;
      rows.push(parent);
      if (!birth || i !== 0) append(parent,moons);
      if (birth && i === 1) append(families[0].parent,families[0].moons);
    }
    if (chart) chart.innermostAu = families[0].parent.orbitRadius;
    return rows;
  }
  const stellarTable = {
    M:[.45,.7],K:[.75,.85],G:[1,1],F:[1.4,1.2],A:[2.3,1.8],B:[7,3],O:[19,5],
    WhiteDwarf:[.72,.34],BlueGiant:[12,12],RedGiant:[3.4,17],NeutronStar:[1.4,.22],BlackHole:[8,.35]
  };
  function sampleChart(draft, system, count, birth, draw) {
    if (count < 2) return null;
    const members = Array.from({length:count}, (_, i) => {
      const key = birth ? draft.members[i] : i===0 ? system.spectrum : ["M","K","G","F","A","WhiteDwarf"][Math.floor(draw()*6)];
      const spec = key === "Vanilla" ? system.spectrum : key;
      const [mass,radius] = stellarTable[spec] ?? stellarTable.G;
      const type = spec === "BlueGiant" || spec === "RedGiant" ? "GiantStar" : spec in {NeutronStar:1,WhiteDwarf:1,BlackHole:1} ? spec : "MainSeqStar";
      const spectrum = spec === "BlueGiant" ? "B" : spec === "RedGiant" ? "M" : type !== "MainSeqStar" ? "X" : spec;
      return {label:String.fromCharCode(65+i),type,spectrum,radius,physicalRadiusAu:.03*radius,mass,dysonLumino:round(mass**.4,3),points:[]};
    });
    let specs;
    if (birth) specs = draft.groups;
    else {
      const row = (id,leftId,rightId,separation) => ({id,leftId,rightId,separation,period:1,inclination:draw()*10,phase:draw()*360});
      specs = [row(5,1,2,count===2?.10:.09)];
      if (count===3) specs.push(row(6,5,3,.27));
      if (count===4) specs.push(row(6,3,4,.09),row(7,5,6,.27));
    }
    const nodes = new Map(members.map((m,i)=>[i+1,{member:m,mass:m.mass,reach:m.physicalRadiusAu}]));
    const groups = [];
    let root;
    for (const g of specs) {
      const left=nodes.get(g.leftId), right=nodes.get(g.rightId);
      const minimum = Math.max(left.reach+right.reach+.01,3*Math.max(left.separation||0,right.separation||0));
      const separation = draft.autoFit || !birth ? Math.max(minimum,Number(g.separation)) : Number(g.separation);
      if (separation+1e-10<minimum || separation>16) throw new RangeError("Stellar orbit clearance");
      const mass = left.mass+right.mass;
      const periodSeconds = Math.sqrt(4*Math.PI**2*separation**3/(1.3538551990520382e-6*mass))*g.period;
      groups.push({id:g.id,leftId:g.leftId,rightId:g.rightId,separationAu:separation,periodSeconds,
        periodMultiplier:g.period,inclinationDegrees:g.inclination,phaseDegrees:g.phase});
      root={left,right,mass,separation,periodSeconds,phase:draw()*Math.PI*2+g.phase*rad,tilt:g.inclination*rad,
        reach:Math.max(left.reach+separation*right.mass/mass,right.reach+separation*left.mass/mass)};
      nodes.set(g.id,root);
    }
    const periods=groups.map(g=>g.periodSeconds);
    const durationSeconds=Math.min(Math.max(...periods),8*Math.min(...periods));
    function project(node,x,z,time) {
      if (node.member) {node.member.points.push([round(x,8),round(z,8)]); return;}
      const angle=node.phase+2*Math.PI*time/node.periodSeconds;
      const dx=node.separation*Math.cos(angle), dz=node.separation*Math.sin(angle)*Math.cos(node.tilt);
      project(node.left,x-dx*node.right.mass/node.mass,z-dz*node.right.mass/node.mass,time);
      project(node.right,x+dx*node.left.mass/node.mass,z+dz*node.left.mass/node.mass,time);
    }
    for (let step=0;step<=256;step++) project(root,0,0,Math.round(step*durationSeconds*60/256)/60);
    const mu=Math.max(.1,Math.min(root.left.mass,root.right.mass)/root.mass);
    const criticalAu=root.separation*(1.60+4.12*mu-5.09*mu*mu);
    const dysonMinAu=Math.max(.10,root.reach+.01);
    return {barycenter:[0,0],groups,members,durationSeconds,criticalAu,innermostAu:0,
      dysonMinAu,dysonMaxAu:Math.max(dysonMinAu+.06,criticalAu*.95)};
  }

  function highlights(systems) {
    const birth=systems[0], pairs=systems.flatMap(s=>s.bodies.map(b=>({b,s})));
    const rocky=pairs.filter(({b})=>!b.isGas), local=rocky.filter(({s})=>s===birth);
    function target({b,s}) {
      return {starId:s.starId,bodyId:b.id,isMoon:b.isMoon,sizeCategory:b.sizeCategory,sizeKnown:true,
        radius:b.radius,sizeMultiplier:b.sizeMultiplier};
    }
    function largest(rows) {
      let best=null;
      for (const row of rows) if (!best || row.b.radius > best.b.radius) best=row;
      return best && target(best);
    }
    const birthLargestRocky=largest(local), galaxyLargestRocky=largest(rocky);
    let leader;
    for (const pair of pairs) if (pair.b.moonCount>(leader?.b.moonCount||0)) leader=pair;
    const outer=systems.slice(1).map(s=>({id:s.starId,n:s.rockyPrimaries+s.giants}));
    const maxPrimaries=Math.max(...outer.map(r=>r.n));
    return {hasBirthSystem:true,birthStarId:1,birthLargestRocky,galaxyLargestRocky,
      birthAndGalaxyLargestSame:birthLargestRocky?.bodyId===galaxyLargestRocky?.bodyId,
      hasUnknownRockySize:false,birthHasUnknownRockySize:false,birthRockyCount:local.length,galaxyRockyCount:rocky.length,
      birthOneXRockyCount:local.filter(r=>r.b.sizeMultiplier===1).length,galaxyOneXRockyCount:rocky.filter(r=>r.b.sizeMultiplier===1).length,
      birthLargestRockyTieCount:local.filter(r=>r.b.radius===birthLargestRocky?.radius).length,
      galaxyLargestRockyTieCount:rocky.filter(r=>r.b.radius===galaxyLargestRocky?.radius).length,
      mostMoonsParent:leader ? {...target(leader),moonCount:leader.b.moonCount} : null,
      peripheralPrimaryRange:{hasPeripheralSystems:true,minPrimaries:Math.min(...outer.map(r=>r.n)),maxPrimaries,maxPrimariesStarId:outer.find(r=>r.n===maxPrimaries).id},
      birthSummary:{starId:1,primaryCount:birth.rockyPrimaries+birth.giants,moonCount:birth.moons,rockyCount:local.length,largestRocky:birthLargestRocky}};
  }
  function summarize(system,bodies) {
    system.bodies=bodies;
    system.giants=bodies.filter(b=>b.isGas).length;
    system.moons=bodies.filter(b=>b.isMoon).length;
    system.rockyPrimaries=bodies.length-system.giants-system.moons;
    system.hasRareReserve=bodies.some(b=>b.rareVeins.some(goal=>goal.guaranteed));
    return system;
  }
  function nativeIllustration(draft, id, native, draw) {
    const source=id===1 ? native.systems[0] : native.systems[1+Math.floor(draw()*(native.systems.length-1))];
    const result=copy(source);
    result.starId=id;
    result.starSeed=Math.floor(draw()*2147483647);
    if (id===1 && draft.rogue) {result.type="VirtualAnchor"; result.spectrum="—";}
    for (const b of result.bodies) {
      b.id=id*100+b.id%100;
      if (b.parentId) b.parentId=id*100+b.parentId%100;
      if (id===1 && draft.rogue) b.solarMultiplier=0;
    }
    return result;
  }
  function encodeLayout(layout) {
    const encode = q => ({minimum:q.min,maximum:q.max,weights:q.weights.slice()});
    return {primaries:encode(layout.primaries),giants:encode(layout.giants),moons:encode(layout.moons),
      rockySizes:{minimum:2,maximum:10,weights:layout.rockySizes.slice()},giantSizes:{minimum:2,maximum:10,weights:layout.giantSizes.slice()},
      rockyMoons:{capacity:layout.rockyCapacity,affinity:layout.rockyAffinity??1},
      giantMoons:{capacity:layout.giantCapacity,affinity:layout.giantAffinity??1},
      ...(layout.rockyCapacityRange?{rockyCapacityRange:encode(layout.rockyCapacityRange)}:{}),
      ...(layout.giantCapacityRange?{giantCapacityRange:encode(layout.giantCapacityRange)}:{})};
  }
  function simulate(draft, baseSnapshot) {
    const all=window.TITAN_WORLDS_SNAPSHOTS.snapshots;
    const reference=baseSnapshot || all[0], vanilla=all.find(s=>s.preset==="VanillaEquivalent");
    const seed=Number(draft.seed), stars=Number(draft.stars), master=draft.preset==="Master" && !draft.rogue;
    if (!Number.isInteger(seed) || seed<0 || seed>99999999 || !Number.isInteger(stars) || stars<20 || stars>80) throw new RangeError("Invalid galaxy scale");
    const expanded=!draft.rogue && draft.preset!=="VanillaEquivalent", astro=expanded && draft.astro;
    const birthLayout=master ? draft.birth : {...draft.birth,rockySizes:draft.layout.rockySizes,giantSizes:draft.layout.giantSizes};
    const birthChoices=expanded && capacityPlan(birthLayout,true), outerChoices=expanded && capacityPlan(draft.layout,false);
    if (expanded) {
      for (const l of [birthLayout,draft.layout]) {
        for (const key of ["rockySizes","giantSizes"]) {
          const weights = l[key], minimum = key === "giantSizes" && draft.orderParentSizes !== false ? 1 : 2;
          if (weights.length!==9 || weights.filter(w=>w>0).length<minimum || weights.some(w=>!Number.isInteger(w)||w<0||w>1000)) throw new RangeError("Invalid size weights");
        }
      }
      if (!birthChoices.pairs.length || !outerChoices.pairs.length) throw new RangeError("No feasible planetary layout");
    }
    const matchingHosts=all.find(s=>s.seed===seed && s.stars===stars);
    const systems=[];
    for (let id=1;id<=stars;id++) {
      const draw=random(seed ^ Math.imul(id,0x9e3779b1)), birth=id===1;
      if (!expanded) {systems.push(nativeIllustration(draft,id,vanilla,draw)); continue;}
      const known=matchingHosts?.systems[id-1], sample=reference.systems[(id-1)%reference.systems.length];
      let type=birth ? "MainSeqStar" : id===stars ? "BlackHole" : id===stars-1 ? "NeutronStar" : id===stars-2 ? "WhiteDwarf" : sample.type==="GiantStar" ? "GiantStar" : "MainSeqStar";
      type=known?.type || type;
      const spectrum=known?.spectrum || (birth ? "G" : ["BlackHole","WhiteDwarf","NeutronStar"].includes(type) ? "X" : ["M","K","G","F","A","B","O"][Math.floor(draw()*7)]);
      const starSeed=known?.starSeed ?? Math.floor(draw()*2147483647);
      const system={starId:id,starSeed,type,spectrum,position:known?.position.slice() || (birth ? [0,0,0] : [(draw()-.5)*25,(draw()-.5)*4,(draw()-.5)*25]),chart:null,evolution:astro?"None":null};
      if (master && draft.multiplicity>1) {
        const distribution=(spectrum==="M"?[402,95,22,1]:spectrum==="O"?[6,21,35,38]:[56,33,8,3]).slice(0,draft.multiplicity);
        const n=birth ? draft.multiplicity : 1+choose(distribution,draw());
        system.chart=sampleChart(draft,system,n,birth,draw);
        if (system.chart && birth) {system.spectrum=system.chart.members[0].spectrum; system.type=system.chart.members[0].type;}
      }
      const layout=birth ? birthLayout : draft.layout;
      const countPlan=birth?birthChoices:outerChoices, stream=layoutStream(seed,id-1,starSeed);
      let effective=layout, allowed=countPlan.rows;
      if (layout.rockyCapacityRange || layout.giantCapacityRange) {
        const caps=countPlan.pairs[choose(countPlan.pairs.map(pair=>pair.weight),stream(6))];
        effective={...layout,rockyCapacity:caps.rocky,giantCapacity:caps.giant};
        allowed=allowed.filter(row=>fits(row.primaries,row.giants,row.moons,caps.rocky,caps.giant,layout,birth));
        system.sampledParentCapacity={rocky:caps.rocky,giant:caps.giant};
      }
      const plan=naturalBodies(effective,allowed,stream,birth,draft.orderParentSizes !== false);
      const bodies=fillBodies(plan,id,astro,system.chart,draw);
      if (astro) {
        const eligible=bodies.filter(b=>!b.isGas && !b.isBirth);
        const reserve = kind => {
          if (!eligible.length) return;
          const b=eligible[Math.floor(draw()*eligible.length)], clusters=2+Math.floor(draw()*4);
          const goal={type:kind,clusters,guaranteed:true};
          b.rareVeins.push(goal);
          b.evolutionVeins.push(goal);
          b.rareVeinCount+=clusters;
        };
        const types=[system.type,...(system.chart?.members||[]).map(m=>m.type)];
        if (types.includes("NeutronStar") || types.includes("BlackHole")) {system.evolution="Remnant"; reserve("Mag");}
        if (system.chart?.members.slice(1).some(m=>m.type==="WhiteDwarf")) {system.evolution="Exposed, WhiteDwarfCompanion"; reserve("Diamond");}
      }
      systems.push(summarize(system,bodies));
    }
    const rows=systems.flatMap(s=>s.bodies), categoryMap=new Map(), multiplicityCounts=[0,0,0,0];
    for (const b of rows) {
      const key=[b.sizeCategory,b.isMoon,b.radius].join("-");
      if (!categoryMap.has(key)) categoryMap.set(key,{category:b.sizeCategory,isMoon:b.isMoon,radius:b.radius,count:0});
      categoryMap.get(key).count++;
    }
    for (const s of systems) multiplicityCounts[(s.chart?.members.length||1)-1]++;
    const algorithmVersion=draft.rogue?20260501:expanded?20260401:20200403;
    const groups=master ? draft.groups.map(g=>({id:g.id,leftId:g.leftId,rightId:g.rightId,separationAu:g.separation,periodSeconds:0,
      periodMultiplier:g.period,inclinationDegrees:g.inclination,phaseDegrees:g.phase})) : [];
    return {preset:draft.preset,seed,stars,astro,expanded,usesNaturalLayout:expanded,virtualAnchor:!!draft.rogue,simulated:true,
      gameDesc:{...copy(reference.gameDesc),seed,requestedStarCount:stars,algorithmVersion},
      contract:{generatorVersion:"review-simulation",inputFingerprint:null,contractSha256:null,birthStarId:1,birthPlanetId:rows.find(b=>b.isBirth)?.id},
      settings:{peripheral:encodeLayout(draft.layout),birth:encodeLayout(birthLayout),memberCount:master?draft.multiplicity:1,
        autoFit:draft.autoFit,members:master ? draft.members.map((m,i)=>({id:i+1,spectrum:m in stellarTable && m.length>1?"Vanilla":m,stellarType:m in stellarTable && m.length>1?m:"Vanilla"})) : null,groups},
      totalBodies:rows.length,terrestrialPrimaries:sum(systems.map(s=>s.rockyPrimaries)),gasGiants:sum(systems.map(s=>s.giants)),
      gasGiantBodies:rows.filter(b=>b.sizeCategory==="GasGiant").length,iceGiantBodies:rows.filter(b=>b.sizeCategory==="IceGiant").length,
      moons:sum(systems.map(s=>s.moons)),categorySizes:[...categoryMap.values()].sort((a,b)=>a.radius-b.radius),
      physicalStars:sum(multiplicityCounts.map((count,i)=>count*(i+1)))-Number(!!draft.rogue),multiplicityCounts,systems,highlights:highlights(systems)};
  }
  simulate.hasFeasible=(layout,birth)=>capacityPlan(layout,birth).pairs.length>0;
  return simulate;
})();

/* Titan Worlds galaxy setup review. The editor owns its draft; navigation only reads the current preview. */
window.TWSetup = (() => {
  "use strict";
  let host, hooks, lang = "zh", draft, preview, previewDraft, previewKey, simulated, invalid = "", failed = false;
  let mode = "Simple", profiles = false, closed = false, profileChoice = "draft", profileName = "";
  let loadedProfile = "", confirmAction = null, advanced = false, detailed = false, member = 0, group = 0;
  let inactiveMaster = null, previousPreset = "LargeWorlds", baseline = "", reviewState = "";
  let pendingTimer, pending = false, jsonText = "", transferNotice = "", fieldPath = "";
  const dirty = () => baseline !== JSON.stringify(draft);
  const remember = () => { baseline = JSON.stringify(draft); };
  const stopPending = () => { clearTimeout(pendingTimer); pending = false; };
  let subview = "overview", systemIndex = 0, target = null, filter = "all", legend = "", pendingScroll;
  const expanded = new Set(), tiers = Array.from({length:9}, (_, i) => 1 + i / 2);
  const L = (zh, en) => lang === "en" ? en : zh;
  const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"})[c]);
  const cp = x => JSON.parse(JSON.stringify(x));
  const eq = (a,b) => JSON.stringify(a) === JSON.stringify(b);
  const list = () => window.TITAN_WORLDS_SNAPSHOTS.snapshots;
  const keys = ["LargeWorlds","MoonRich","MorePlanets","Mixed","VanillaEquivalent"];
  const names = {LargeWorlds:["大型世界","Large worlds"], MoonRich:["卫星丰富","Moon-rich"], MorePlanets:["更多行星","More planets"], Mixed:["混合配置","Mixed"], VanillaEquivalent:["原版等价","Vanilla equivalent"], Master:["大师设计","Master design"]};
  const types = {Rocky:["岩质天体","Rocky"], GasGiant:["气态巨星","Gas giant"], IceGiant:["冰巨星","Ice giant"], Unknown:["气态／冰巨星","Gas / ice giant"]};
  const descriptions = [
    ["全银河更常出现大型天体。出生卫星固定 1×，同星系其他天体尺寸随机。","Larger worlds are more common. Your starting moon stays 1×. Its neighbors vary in size."],
    ["外围星系拥有更多卫星，单个父体可容纳更多卫星。","Adds moons and raises parent capacity in outer systems."],
    ["增加外围星系主行星数量，探索更密集的行星系统。","Increases primary planet counts in outer systems."],
    ["混合不同数量、尺寸的岩质天体与巨星。","Mixes rocky and giant sizes with varied body counts."],
    ["沿用原版星系布局、天体数量与轨道。","Keeps the stock galaxy layout, body counts and orbits."]
  ];
  const name = k => L(...(names[k] || [k,k]));
  const layoutTitle = d => d.rogue?L("流浪开局","Rogue start"):d.preset==="Master"?name("Master"):matched(d)?name(matched(d)):L("自定义配置","Custom layout");
  const modeName = m => ({Simple:L("简单","Simple"),Expert:L("专家","Expert"),Master:L("大师","Master"),Profiles:L("用户配置","Profiles")})[m];
  const typeName = b => b.sizeCategory === "Rocky" ? b.isMoon ? L("岩质卫星","Rocky moon") : L("岩质行星","Rocky planet") : L(...(types[b.sizeCategory] || types.Unknown));
  const spectra = {Vanilla:["随机主序","Random main sequence"],WhiteDwarf:["白矮星","White dwarf"],BlueGiant:["蓝巨星","Blue giant"],RedGiant:["红巨星","Red giant"],NeutronStar:["中子星","Neutron star"],BlackHole:["黑洞","Black hole"]};
  const spectrum = k => spectra[k] ? L(...spectra[k]) : k;
  const countLabels = {primaries:["主行星数（含巨星）","Primary planets (includes giants)"],giants:["气态／冰巨星数","Gas / ice giants"],moons:["卫星数","Moons"]};
  const limits = {primaries:[1,16],giants:[0,16],moons:[0,31]};
  const weights = (min,max,values) => ({min,max,weights:values || Array(max-min+1).fill(1)});
  const layout = preset => {
    const p = {primaries:weights(2,12,[2,4,7,10,12,12,10,7,4,2,1]),giants:weights(0,4,[14,28,14,4,1]),moons:weights(0,12,[4,6,9,11,13,12,10,8,6,4,3,2,1]),rockySizes:[38,30,20,12,7,4,2,1,1],giantSizes:[42,28,18,10,6,3,2,1,1],rockyCapacity:3,giantCapacity:6,rockyAffinity:1,giantAffinity:3};
    if (preset === "LargeWorlds") Object.assign(p,{rockySizes:[1,2,4,5,6,5,4,2,1],giantSizes:[0,2,4,6,5,4,3,2,1]});
    if (preset === "MorePlanets") p.primaries = weights(8,13,[2,4,5,5,3,1]);
    if (preset === "MoonRich") Object.assign(p,{moons:weights(8,16,[1,2,3,4,5,4,3,2,1]),rockyCapacity:4,giantCapacity:8,rockyAffinity:2,giantAffinity:6});
    if (preset === "Mixed") Object.assign(p,{giants:weights(0,3,[2,6,3,1]),rockySizes:[6,5,5,4,3,2,2,1,1],giantSizes:[5,5,5,4,3,2,2,1,1]});
    return p;
  };
  function template(n) {
    const group = (id,leftId,rightId,separation) => ({id,leftId,rightId,separation,period:1,inclination:0,phase:0});
    const groups = n > 1 ? [group(5,1,2,n === 2 ? .10 : .09)] : [];
    if (n === 3) groups.push(group(6,5,3,.27));
    if (n === 4) groups.push(group(6,3,4,.09), group(7,5,6,.27));
    return {multiplicity:n,members:["Vanilla","M","K","M"].slice(0,n),groups,autoFit:n>1};
  }
  function make(preset, seed=24681357, stars=20, orderParentSizes=true) {
    const birth = layout("Master");
    Object.assign(birth,{primaries:weights(9,9),giants:weights(1,1),moons:weights(6,6)});
    const d={preset,seed,stars,orderParentSizes,astro:preset!=="VanillaEquivalent",rogue:false,layout:layout(preset),birth,...template(preset==="Master"?4:1)};
    const recorded=list().find(s=>s.preset===preset)?.settings;
    const adapt = p => {
      const t=layout(preset);
      for (const key of Object.keys(countLabels)) t[key]=weights(p[key].minimum,p[key].maximum,[...p[key].weights]);
      for (const key of ["rockySizes","giantSizes"]) t[key]=tiers.map(v=>p[key].weights[v*2-p[key].minimum]||0);
      for (const key of ["rocky","giant"]) {t[key+"Capacity"]=p[key+"Moons"].capacity;t[key+"Affinity"]=p[key+"Moons"].affinity;}
      return t;
    };
    if (recorded?.peripheral) d.layout=adapt(recorded.peripheral);
    if (recorded?.birth) d.birth=adapt(recorded.birth);
    if (preset==="Master" && recorded?.groups) d.groups=recorded.groups.map(o=>({id:o.id,leftId:o.leftId,rightId:o.rightId,separation:o.separationAu,period:o.periodMultiplier,inclination:o.inclinationDegrees,phase:o.phaseDegrees}));
    return d;
  }
  function exactModel(d) {
    if (d.rogue || (d.orderParentSizes === false && d.preset !== "VanillaEquivalent")) return null;
    const key=d.preset==="Master"?"Master":matched(d);
    if(!key)return null;
    const canon = make(key,+d.seed,+d.stars);
    const matches = eq(d.layout,canon.layout) && (key !== "Master" || (d.multiplicity===4 && d.autoFit===canon.autoFit && eq(d.members,canon.members) && eq(d.groups,canon.groups) && eq(d.birth,canon.birth)));
    return matches ? list().find(s => s.seed===+d.seed && s.stars===+d.stars && s.preset===key && (key==="VanillaEquivalent" || s.astro===d.astro)) : null;
  }
  function matched(d=draft) {
    return !d.rogue && d.preset!=="Master" && keys.find(k => (d.preset==="VanillaEquivalent") === (k==="VanillaEquivalent") && eq(d.layout,make(k).layout));
  }
  const get = path => path.split(".").reduce((o,k)=>o[k],draft);
  const set = (path,value) => {
    const parts = path.split("."), key = parts.pop();
    parts.reduce((o,k)=>o[k],draft)[key] = value;
  };
  const validN = (n,min,max,integer=true) => typeof n==="number" && Number.isFinite(n) && (!integer || Number.isInteger(n)) && n>=min && n<=max;
  const problem = (label,a,b) => L(label+"：请输入 "+a+"–"+b+" 范围内的数值。", label+" requires a value between "+a+" and "+b+".");
  function validation(d=draft) {
    fieldPath="";
    const error=(path,text)=>{fieldPath=path;return text;};
    if (!validN(d.seed,0,99999999)) return error("seed",problem(L("星系种子","Galaxy seed"),0,99999999));
    if (!validN(d.stars,20,80)) return error("stars",problem(L("星系数量","System count"),20,80));
    if (d.rogue || d.preset==="VanillaEquivalent") return "";
    for (const scope of d.preset==="Master"?["layout","birth"]:["layout"]) {
      const p=d[scope],at=(path,msg)=>error(scope+"."+path,msg);
      for (const [key,limitsForCount] of Object.entries(limits)) {
        const q=p[key],[low,high]=limitsForCount,title=L(...countLabels[key]);
        if (!validN(q.min,low,high)) return at(key+".min",problem(title,low,high));
        if (!validN(q.max,q.min,high)) return at(key+".max",problem(title,q.min,high));
        if (q.weights.length!==q.max-q.min+1 || q.weights.some(w=>!validN(w,0,1000)) || !q.weights.some(w=>w>0))
          return at(key+".weights",L(title+"至少需要一个正权重，各档范围 0–1000。",title+" needs a positive weight. Each weight must be 0–1000."));
      }
      for (const key of ["rockySizes","giantSizes"]) {
        const minimum = key === "giantSizes" && d.orderParentSizes ? 1 : 2;
        if (p[key].length!==9 || p[key].some(v=>!validN(v,0,1000)) || p[key].filter(v=>v>0).length<minimum)
          return at(key,L("至少启用 "+minimum+" 个尺寸档位，各档权重范围 0–1000。","Enable at least "+minimum+" size tier"+(minimum===1?"":"s")+" with weights of 0–1000."));
      }
      for(const kind of ["rocky","giant"]){
        const cap=kind+"Capacity",range=p[cap+"Range"];
        if(!validN(p[cap],0,8))return at(cap,problem(L("单个父体卫星上限","Moon limit per parent"),0,8));
        if(!validN(p[kind+"Affinity"],0,1000))return at(kind+"Affinity",problem(L("父体相对权重","Parent affinity"),0,1000));
        if(!range)continue;
        if(!validN(range.min,0,8)||!validN(range.max,range.min,8))return at(cap+"Range."+(!validN(range.min,0,8)?"min":"max"),problem(L("父体容量范围","Parent capacity range"),0,8));
        if(range.weights.length!==range.max-range.min+1||range.weights.some(w=>!validN(w,0,1000))||!range.weights.some(w=>w>0))
          return at(cap+"Range.weights",L("至少启用一个容量档位，各档范围 0–1000。","Enable a capacity tier with weights of 0–1000."));
      }
      if (!window.TWSimulate.hasFeasible(p,scope==="birth")) return at("moons.min",L("数量与父体容量无法组成有效星系。请调整卫星数或父体容量。","No feasible system. Adjust moon counts or parent capacities."));
    }
    for (const [i,o] of d.groups.entries()) {
      const at=(k,msg)=>error("groups."+i+"."+k,msg);
      if (!validN(o.separation,.02,16,false)) return at("separation",problem(L("轨道间距","Separation"),.02,16));
      if (!validN(o.period,1,8,false)) return at("period",problem(L("公转周期倍率","Period factor"),1,8));
      if (!validN(o.inclination,-90,90,false)) return at("inclination",problem(L("倾角","Inclination"),-90,90));
      if (!validN(o.phase,0,359.999999,false)) return at("phase",L("相位范围为 0° 至小于 360°。","Phase must be at least 0° and below 360°."));
      if (!d.autoFit && (o.leftId>=5 || o.rightId>=5)) {
        const inner=d.groups.filter(g=>[o.leftId,o.rightId].includes(g.id)).map(g=>g.separation);
        if (inner.length && o.separation<3*Math.max(...inner)-1e-8) return at("separation",L("外轨道间距需至少达到内轨道间距的 3 倍。","Exact outer separation must be at least three times the inner separation."));
      }
    }
    return "";
  }
  function waitForPreview(delay=250) {
    stopPending();pending=true;
    pendingTimer=setTimeout(()=>{pending=false;render();},delay);
  }
  const fieldError = path => fieldPath===path&&invalid?'<small class="su-field-error" role="alert" id="su-field-error">'+esc(invalid)+'</small>':"";
  function refreshData() {
    invalid=validation();
    if (invalid || failed || pending || reviewState==="dyson" || reviewState==="combat") return;
    const key=JSON.stringify(draft);
    if (key===previewKey && preview) return;
    const match=exactModel(draft);
    try {
      const next=match || window.TWSimulate(cp(draft),list().find(s=>s.preset===draft.preset));
      if (!next?.systems?.length) throw new Error("empty preview");
      preview=next;previewDraft=cp(draft);
      simulated=!match; previewKey=key;
    } catch (error) {
      previewKey=null;fieldPath="groups."+group+".separation";
      if(error.message==="Stellar orbit clearance")invalid=L("恒星间距无法容纳成员。请增大间距或启用自动调整。","Orbit clearance is too small. Increase separation or turn on automatic spacing.");
      else failed=true;
    }
  }
  const button = (action, label, cls="", value="", options="") => `<button type="button" data-sa="${action}" data-sv="${esc(value)}" class="su-btn ${cls}" ${options}>${label}</button>`;
  const card = (title,content,cls="",id="") => `<section class="su-card ${cls}" ${id?'id="'+id+'"':''}>${title?'<h3>'+title+'</h3>':''}${content}</section>`;
  const selected = value => value?"selected":"";
  const pill = (val,cls="") => `<span class="su-pill ${cls}">${val}</span>`;
  const sizePill = v => pill(v==null?"—":v+"×",v>=4?"su-large":v>1?"ice":"");
  const T = (label,value) => `<div class="su-kv"><span>${esc(label)}</span><strong>${esc(value)}</strong></div>`;
  function num(path,label,min,max,step=1,compact=false) {
    const value=get(path), bad=fieldPath===path||!validN(value,min,max,Number.isInteger(step));
    const buttons = `<span class="su-step ${compact?'mini':''}">${button("step","−","","-1",`data-path="${path}" aria-label="${esc(label)} −"`)}<input data-path="${path}" data-min="${min}" data-max="${max}" data-step="${step}" inputmode="${Number.isInteger(step)?'numeric':'decimal'}" aria-label="${esc(label)}" aria-invalid="${bad}" ${fieldPath===path?'aria-describedby="su-field-error"':''} value="${esc(value)}">${button("step","+","","1",`data-path="${path}" aria-label="${esc(label)} +"`)}</span>`;
    return compact?buttons:`<div class="su-control"><label>${esc(label)}</label>${buttons}</div>${fieldError(path)}`;
  }
  function pictogram(i) {
    const color=["#65d7eb","#98b3ef","#efb982","#7bd1be","#a4bdc8"][i];
    const bodies=[
      '<circle cx="29" cy="23" r="10"/><path d="M20 22q10-8 19-2m-18 7q11-7 16-5"/><ellipse cx="29" cy="23" rx="20" ry="5" transform="rotate(-25 29 23)"/>',
      '<ellipse cx="28" cy="23" rx="17" ry="10" transform="rotate(-30 28 23)"/><circle cx="28" cy="23" r="6"/><circle cx="14" cy="26" r="3"/><circle cx="39" cy="13" r="2"/>',
      '<path d="M7 34Q23 11 50 10M12 38Q28 16 51 17"/><circle cx="17" cy="27" r="4"/><circle cx="32" cy="16" r="6"/><circle cx="43" cy="20" r="2"/>',
      '<ellipse cx="28" cy="23" rx="20" ry="11" transform="rotate(18 28 23)"/><circle cx="21" cy="22" r="6"/><circle cx="36" cy="26" r="4"/><circle cx="39" cy="15" r="2"/>',
      '<circle cx="28" cy="23" r="11"/><ellipse cx="28" cy="23" rx="5" ry="11" transform="rotate(18 28 23)"/><path d="M17 21q10 5 22 3"/>'
    ];
    return `<svg class="su-preset-art" viewBox="0 0 56 46" aria-hidden="true" style="color:${color}"><g fill="none" stroke="currentColor" stroke-width="1.15">${bodies[i]}</g><g fill="currentColor" opacity=".55"><circle cx="9" cy="10" r=".8"/><circle cx="46" cy="34" r="1"/><circle cx="49" cy="6" r=".6"/></g></svg>`;
  }
  function presets() {
    const active=matched();
    return card(L("玩法预设","Gameplay presets"),(!active?'<p class="su-notice">'+(loadedProfile?L("已加载配置 · ","Loaded profile · ")+esc(profileTitle(loadedProfile)):L("当前为自定义配置","Customized draft"))+'</p>':'')+
      keys.map((k,i)=>button("preset",pictogram(i)+`<span class="su-preset-copy"><b>${name(k)}</b><small>${L(...descriptions[i])}</small></span>${k===active?pill(L("当前","Current"),"ice"):'<span class="su-preset-next">›</span>'}`, "su-preset "+selected(active===k),k,draft.rogue?"disabled":"")).join(""),"su-presets");
  }
  function scaling() {
    const seedError=fieldError("seed");
    return card(L("种子与规模","Seed & scale"),`<div class="su-control"><label for="su-seed">${L("星系种子","Galaxy seed")}</label><input id="su-seed" inputmode="numeric" pattern="[0-9]{1,8}" maxlength="8" placeholder="0–99999999" data-path="seed" aria-invalid="${!!seedError}" ${seedError?'aria-describedby="su-field-error"':''} value="${esc(draft.seed)}">${button("random",L("随机","Random"))}</div>${seedError}
      <div class="su-control"><label for="su-stars">${L("星系数量","Systems")}</label><input id="su-stars" aria-label="${L("星系数量滑块","System count slider")}" type="range" data-slider="stars" min="20" max="80" value="${esc(draft.stars)}">${num("stars",L("星系数量","System count"),20,80,1,true)}</div>${fieldError("stars")}`+astroControl());
  }
  const onoff = val => val?L("开启","On"):L("关闭","Off");
  function toggle(path,title,notes,disabled=false) {
    return `<div class="su-toggle"><span><b>${title}</b><small>${notes}</small></span>${button("toggle",'<i class="su-toggle-track" aria-hidden="true"></i>'+onoff(get(path)&&!disabled),selected(get(path)&&!disabled),path,`role="switch" aria-label="${esc(title)}" aria-checked="${get(path)&&!disabled}" ${disabled?'disabled':''}`)}</div>`;
  }
  const astroControl = () => toggle("astro",L("天体物理规则","Astrophysical rules"),draft.preset==="VanillaEquivalent"||draft.rogue?L("仅在扩展倍率布局中生效。","Requires an expanded multiplier layout."):L("恒星影响环境和稀有矿藏。","Stellar conditions shape environments and rare reserves."),draft.preset==="VanillaEquivalent"||draft.rogue);
  function simple() {
    return presets()+scaling()+card("",button("advanced",(advanced?"▾ ":"▸ ")+L("高级与实验选项","Advanced & experimental"),"su-disclosure")+
      (advanced?toggle("rogue",L("实验性功能 · 流浪（无恒星）开局","Experimental · Rogue start"),L("静止虚拟锚点，无日照、太阳能或戴森系统。","Stationary virtual anchor with no sunlight, solar power or Dyson system.")):"")+
      (draft.rogue?'<p class="su-warn">'+L("实验性流浪开局已启用，仅限简单模式。","Experimental rogue start active. Only Simple mode is available.")+'</p>':""));
  }
  const countTitle = key => L(...countLabels[key]);
  function countCard(scope,key) {
    const path=scope+"."+key,q=get(path), fixed=q.min===q.max,[lo,hi]=limits[key];
    const options = scope==="birth"?"":`<div class="su-segments">${button("countMode",L("固定数量","Fixed count"),selected(fixed),path+":fixed")}${button("countMode",L("加权范围","Weighted range"),selected(!fixed),path+":range")}</div>`;
    const fields=fixed?num(path+".min",L("数量","Count"),lo,hi):num(path+".min",L("下限","Minimum"),lo,hi-1)+num(path+".max",L("上限","Maximum"),lo+1,hi);
    const rel=fixed?"":button("expand",(expanded.has(path)?"▾ ":"▸ ")+L("相对权重","Relative weights"),"su-disclosure",path)+(expanded.has(path)?weightBars(path+".weights",q.weights.map((_,i)=>String(q.min+i)),countTitle(key)):"")+fieldError(path+".weights");
    return card(countTitle(key),options+fields+rel);
  }
  function weightBars(base,labels,title) {
    const values=get(base),peak=Math.max(10,...values.filter(Number.isFinite));
    return '<div class="su-weight-grid" data-weight-grid="'+base.split(".").at(-1)+'">'+values.map((v,i)=>{
      const path=base+"."+i,label=title+" · "+labels[i],value=Math.max(0,Number(v)||0);
      return `<div class="su-weight"><strong>${esc(labels[i])}</strong><button type="button" class="su-bar" data-weight-path="${path}" data-peak="${peak}" role="slider" aria-label="${esc(label)}" aria-valuemin="0" aria-valuemax="1000" aria-valuenow="${value}" title="${esc(label)}"><i style="height:${value/peak*100}%"></i></button>${num(path,label,0,1000,1,true)}</div>`;
    }).join("")+'</div>';
  }
  function weightGrid(scope,key) {
    const path=scope+"."+key,title=key==="rockySizes"?L("岩质行星与卫星尺寸","Rocky worlds & moons"):L("气态／冰巨星尺寸","Gas / ice giants");
    const hint=key==="giantSizes" && draft.orderParentSizes
      ? L("至少启用一档巨星尺寸。权重越高，出现越频繁。","Enable one or more giant sizes. Higher weights occur more often.")
      : L("至少启用两档尺寸。权重越高，出现越频繁。","Enable two or more tiers. Higher weights occur more often.");
    return '<div class="su-grid-title">'+title+'</div><p>'+hint+'</p>'+weightBars(path,tiers.map(t=>t+"×"),title)+fieldError(path);
  }
  function editLayout(scope) {
    return Object.keys(countLabels).map(k=>countCard(scope,k)).join("")+
      card(L("单个父体卫星上限","Moon limit per parent"),capacity(scope,"rocky")+capacity(scope,"giant")+
      button("expand",(expanded.has(scope+".cap")?"▾ ":"▸ ")+L("相对权重","Relative weights"),"su-disclosure",scope+".cap")+(expanded.has(scope+".cap")?num(scope+".rockyAffinity",L("岩质父体权重","Rocky affinity"),0,1000)+num(scope+".giantAffinity",L("巨星父体权重","Giant affinity"),0,1000):""))+
      card(L("尺寸权重 · 1×–5×","Size weights · 1×–5×"),weightGrid(scope,"rockySizes")+weightGrid(scope,"giantSizes"),"su-weights","su-weights-"+scope);
  }
  function capacity(scope,kind) {
    const label=kind==="rocky"?L("岩质父体","Rocky parent"):L("巨星父体","Giant parent");
    const base=scope+"."+kind+"Capacity", path=base+"Range",r=get(path);
    const chooser='<div class="su-cap-heading"><b>'+label+'</b><div class="su-segments">'+button("capacity",L("固定数量","Fixed count"),selected(!r),base+":fixed")+button("capacity",L("加权范围","Weighted range"),selected(!!r),base+":range")+'</div></div>';
    if(!r)return chooser+num(base,label+" · "+L("容量上限","Capacity limit"),0,8);
    const rel=button("expand",(expanded.has(path)?"▾ ":"▸ ")+L("容量相对权重","Capacity weights"),"su-disclosure",path);
    return chooser+'<p class="su-cap-note">'+L("浏览器模拟 · 每个星系抽取一次可行容量。","Browser simulation · samples a feasible capacity for each system.")+'</p>'+num(path+".min",L("容量下限","Minimum capacity"),0,8)+num(path+".max",L("容量上限","Maximum capacity"),0,8)+rel+
      (expanded.has(path)?weightBars(path+".weights",r.weights.map((_,i)=>String(r.min+i)),label):"")+fieldError(path+".weights");
  }
  function expert() {
    return card(L("预设与星系规模","Presets & galaxy scale"),`<div class="su-chips">${keys.map(k=>button("preset",name(k),selected(matched()===k),k)).join("")}</div>`)+scaling()+
      (draft.preset==="VanillaEquivalent"?card(name(draft.preset),L("选择扩展预设即可编辑数量、尺寸与轨道。","Choose an expanded preset to edit counts, sizes and orbits.")):
       card(L("布局作用范围","Editing scope"),'<p>'+L("数量和卫星分配只作用于外围星系。大师模式可编辑出生系。","Counts and moon placement apply to outer systems. Use Master to edit the starting system.")+'</p><p>'+(draft.orderParentSizes
         ? L("岩质天体和巨星的尺寸权重适用于全银河。岩质大尺寸优先分配给主行星，避免卫星大于母星；出生卫星固定为 1×。","Rocky and giant size weights apply galaxy-wide. Larger rocky draws take primary slots first so moons do not exceed their host; your starting moon stays at 1×.")
         : L("岩质天体和巨星的尺寸权重适用于全银河。你降落的出生卫星固定为 1×。","Rocky and giant size weights apply galaxy-wide. Your starting moon stays at 1×."))+'</p>')+editLayout("layout"));
  }
  function birthSummary(p) {
    return Object.keys(countLabels).map(k=>countTitle(k)+" "+(p[k].min===p[k].max?p[k].min:p[k].min+"–"+p[k].max)).join(" · ");
  }
  function templateName(n) { return [L("单星","Single star"),L("中心双星","Central binary"),L("中心三星","Central triple"),L("中心四星（2+2）","Central quadruple (2+2)")][n-1]; }
  function master() {
    const n=draft.multiplicity;
    const templates=card(L("出生星系模板","Starting system template"),'<div class="su-templates">'+[1,2,3,4].map(k=>button("template",templateName(k),selected(k===n),k)).join("")+'</div><p>'+L("出生星系有 "+n+" 颗恒星，其余星系有 "+(n===1?"1":"1–"+n)+" 颗。","The starting system has "+n+" star"+(n>1?"s":"")+". Other systems have "+(n===1?"one star.":"1–"+n+" stars."))+'</p>');
    const details=card("",button("detailed",(detailed?"▾ ":"▸ ")+L("详细设置","Detailed settings"),"su-disclosure"));
    if (!detailed) return templates+scaling()+details;
    const colors=["#7ecbe3","#efa385","#ffc58e","#f9db9b","#eceac0","#d5e8f8","#a4d7ff","#81b8fa","#e2e6f4","#8fbfff","#eeae8c","#c9acf4","#afb6c9"];
    const chips=["Vanilla","M","K","G","F","A","B","O","WhiteDwarf","BlueGiant","RedGiant","NeutronStar","BlackHole"];
    const stars=card(L("中心恒星成员","Central stars"),'<div class="su-segments">'+draft.members.map((s,i)=>button("member",String.fromCharCode(65+i)+(i===0?L(" · 出生星"," · Birth star"):""),selected(i===member),i)).join("")+'</div>'+
      (member===0?'<p>'+L("A 保留出生星的原版星型与外观。","A retains the native birth star’s type and appearance.")+'</p>': '<div class="su-chips">'+chips.map((s,i)=>button("spectrum",spectrum(s),selected(s===draft.members[member]),s,'style="--su-spectrum:'+colors[i]+'"')).join("")+'</div>'));
    const o=draft.groups[group];
    const node=id=>id<5?String.fromCharCode(64+id):L("轨道组 ","Group ")+id;
    const orbits=o?card(L("恒星层级轨道","Stellar hierarchy orbits"),'<div class="su-segments">'+button("fit",L("自动调整最小间距","Fit minimum spacing"),selected(draft.autoFit),"auto")+button("fit",L("使用指定间距","Use exact spacing"),selected(!draft.autoFit),"exact")+'</div><div class="su-segments">'+draft.groups.map((item,i)=>button("group",node(item.id),selected(group===i),i)).join("")+'</div><p>'+node(o.id)+" → "+node(o.leftId)+" + "+node(o.rightId)+'</p>'+
      num("groups."+group+".separation",L("间距（AU）","Separation (AU)"),.02,16,.01)+num("groups."+group+".period",L("公转周期倍率","Period factor"),1,8,.1)+num("groups."+group+".inclination",L("倾角（°）","Inclination (°)"),-90,90)+num("groups."+group+".phase",L("相位（°）","Phase (°)"),0,359)):"";
    return templates+scaling()+details+stars+orbits+["birth","layout"].map(scope=>card("",button("expand",(expanded.has(scope)?"▾ ":"▸ ")+(scope==="birth"?L("出生星系行星","Starting system planets"):L("其余星系行星","Planets in other systems")),"su-disclosure",scope)+'<p>'+esc(birthSummary(draft[scope]))+'</p>')+(expanded.has(scope)?editLayout(scope):"")).join("");
  }
  const sampleKey="titan-worlds-review.profiles.v1";
  let saved;
  function readProfiles() {
    try {
      const data=JSON.parse(localStorage.getItem(sampleKey));
      if(Array.isArray(data)){
        const profiles=data.filter(p=>p && typeof p.id==="string" && p.draft?.layout && p.draft?.birth && p.draft?.groups && p.draft?.members && names[p.draft.preset]);
        for (const p of profiles) p.draft.orderParentSizes ??= false;
        return profiles;
      }
    } catch {}
    return [{id:"lunar",title:["月环观测站","Lunar observatory"],mode:"Expert",draft:make("MoonRich",24681357,32)},{id:"binary",title:["双星远征","Binary expedition"],mode:"Master",draft:{...make("Master",12345678,24),...template(2)}}];
  }
  function persistProfiles() {
    try {localStorage.setItem(sampleKey,JSON.stringify(saved));} catch {hooks.onToast?.(L("此浏览器仅在本次会话保存配置。","This browser can keep profiles for this session only."));}
  }
  function profileTitle(id) {
    const title=saved.find(p=>p.id===id)?.title;
    return Array.isArray(title)?L(...title):title||"";
  }
  function browsed() {
    if (keys.includes(profileChoice)) return {draft:make(profileChoice,draft.seed,draft.stars),mode:"Simple",title:name(profileChoice)};
    const item=saved.find(p=>p.id===profileChoice);
    return item?{...item,title:profileTitle(item.id)}:{draft,mode,title:L("当前草稿","Current draft")};
  }
  function profilePanes() {
    const item=browsed(),d=item.draft;
    const favored=values=>values.flatMap((v,i)=>v&&v===Math.max(...values)?[tiers[i]+"×"]:[]).join(" / ")||"—";
    const itemBtn=(id,title,meta="")=>button("browse",esc(title)+(meta?'<small>'+esc(meta)+'</small>':""),selected(profileChoice===id)+" su-list-item",id);
    const left=card("",itemBtn("draft",L("当前草稿","Current draft")))+card(L("内置预设","Built-in presets"),keys.map(k=>itemBtn(k,name(k))).join(""))+card(L("已保存的用户配置","Saved user profiles"),saved.map(s=>itemBtn(s.id,profileTitle(s.id),modeName(s.mode)+(s.updated?" · "+new Date(s.updated).toLocaleDateString(lang==="zh"?"zh-CN":"en"):""))).join("")||'<p>'+L("暂无配置","No saved profiles")+'</p>');
    const rows=T(L("编辑模式","Editor mode"),modeName(item.mode))+T(L("布局","Layout"),layoutTitle(d))+T(L("星系种子","Galaxy seed"),d.seed)+T(L("星系数量","Systems"),d.stars)+T(L("天体物理规则","Astrophysical rules"),onoff(d.astro&&!d.rogue&&d.preset!=="VanillaEquivalent"))+T(L("流浪开局","Rogue start"),onoff(d.rogue))+
      T(L("中心恒星","Central members"),d.members.map(spectrum).join(" · "))+T(L("行星数量 · 外围","Outer system counts"),birthSummary(d.layout))+T(L("单个父体卫星上限 · 岩质／巨星","Moon limit per parent · rocky / giant"),d.layout.rockyCapacity+" / "+d.layout.giantCapacity)+T(L("最常见的岩星尺寸","Most likely rocky size"),favored(d.layout.rockySizes))+T(L("最常见的巨星尺寸","Most likely giant size"),favored(d.layout.giantSizes));
    const right=card(esc(item.title),rows+profileParameters(d)+(profileChoice!=="draft"?button("loadProfile",L("载入当前草稿","Load into current draft"),"primary full"):""))+
      (d.preset==="Master"?card(L("出生星系设计","Starting system design"),T(L("模板","Template"),templateName(d.multiplicity))+T(L("出生星系行星","Birth system counts"),birthSummary(d.birth))+T(L("恒星间距","Stellar spacing"),d.groups.map(o=>"#"+o.id+" · "+o.separation+" AU").join(" / ")||"—")):"")+
      card(L("保存新配置","Save new profile"),'<p>'+ (draft.rogue?L("关闭流浪开局后可保存配置。","Turn off rogue start to save a profile."):L("另存当前草稿，保留正在浏览的配置。","Save a separate copy of your current draft."))+'</p><div class="su-control"><input class="su-profile-name" aria-label="'+L("新配置名称","New profile name")+'" data-profile-name maxlength="60" value="'+esc(profileName)+'" placeholder="'+L("新配置名称","New profile name")+'">'+button("saveProfile",L("另存为","Save as"),"", "",'id="su-save-profile" '+(!profileName.trim()||invalid||draft.rogue?'disabled':''))+'</div>')+
            (item.id?card("",button("renameProfile",L("用输入的名称重命名","Rename using entered name"))+" "+button("removeProfile",L("删除配置","Delete profile"),"warning")):"")+
      card(L("配置 JSON","Configuration JSON"),'<label for="su-json">'+L("复制当前草稿，或粘贴从游戏导出的配置。","Copy the current draft or paste a profile exported from the game.")+'</label><textarea id="su-json" rows="3" maxlength="16384" spellcheck="false">'+esc(jsonText)+'</textarea><div class="su-chips">'+button("exportJson",L("复制 JSON 到剪贴板","Copy JSON to clipboard"),"","",draft.rogue||invalid?"disabled":"")+button("importJson",L("导入 JSON","Import JSON"))+'</div><p role="status">'+esc(transferNotice)+'</p>',"","su-transfer");
    return `<div class="su-split su-profiles"><div class="su-scroll su-left">${left}</div><div class="su-scroll su-right-body">${right}</div></div>`;
  }
  function profileParameters(d) {
    const range=q=>q.min+(q.max===q.min?"":"–"+q.max)+" · "+q.weights.join(" / ");
    const scope=(title,p)=>'<h4>'+title+'</h4>'+Object.keys(countLabels).map(k=>T(countTitle(k),range(p[k]))).join("")+
      ["rocky","giant"].map(k=>{
        const label=k==="rocky"?L("岩质父体","Rocky parent"):L("巨星父体","Giant parent");
        return T(label+" · "+L("容量","Capacity"),p[k+"CapacityRange"]?range(p[k+"CapacityRange"]):p[k+"Capacity"])+T(label+" · "+L("相对权重","Affinity"),p[k+"Affinity"]);
      }).join("")+T(L("岩质尺寸权重 · 1–5×","Rocky size weights · 1–5×"),p.rockySizes.join(" / "))+T(L("巨星尺寸权重 · 1–5×","Giant size weights · 1–5×"),p.giantSizes.join(" / "));
    return '<details class="su-profile-parameters"><summary>'+L("完整参数与相对权重","Full parameters & relative weights")+'</summary>'+
      scope(L("外围星系","Outer systems"),d.layout)+(d.preset==="Master"?scope(L("出生星系","Starting system"),d.birth)+T(L("自动调整最小间距","Fit minimum spacing"),onoff(d.autoFit))+
      d.groups.map(o=>T(L("轨道组 ","Orbit group ")+o.id,"#"+o.leftId+" + #"+o.rightId+" · "+o.separation+" AU · "+L("周期 ","period ")+o.period+"× · "+L("倾角 ","tilt ")+o.inclination+"° · "+L("相位 ","phase ")+o.phase+"°")).join(""):"")+'</details>';
  }
  const fmt = (n,d=3) => Number.isFinite(n)?String(+n.toFixed(d)):"—";
  const colors=["#69dcec","#eaaa79","#9ce2bd","#bfabff"];
  function orbitalIcon() {
    return '<svg viewBox="0 0 90 54" class="su-orbit-icon" aria-hidden="true"><g fill="none" stroke="currentColor"><ellipse cx="44" cy="27" rx="32" ry="10" transform="rotate(-23 44 27)"/><ellipse cx="44" cy="27" rx="21" ry="17" transform="rotate(-23 44 27)" opacity=".45"/><circle cx="44" cy="27" r="12"/><path d="M34 23q10-7 19 0m-19 5q9-7 20-2" opacity=".5"/></g><circle fill="currentColor" cx="69" cy="11" r="2"/><circle fill="currentColor" cx="19" cy="42" r="1.5"/></svg>';
  }
  function bodyLocation(system, body) {
    const where = L("星系 ", "System ") + system.starId;
    if (!body) return where;
    const parent = body.isMoon && system.bodies.find(candidate => candidate.id === body.parentId);
    const orbit = L("轨道 ", "orbit ") + (parent ? parent.orbitIndex : body.orbitIndex);
    return where + " · " + (parent ? orbit + L(" · 卫星轨道 ", " · moon orbit ") + body.orbitIndex : orbit);
  }

  function highlights() {
    const h = preview.highlights, rows = [];
    function line(heading, value, star, body, tools = "") {
      const locate = star ? button("jump", L("定位查看", "Locate") + " ↗", "su-jump", star + "/" + (body || "")) : "";
      rows.push('<div class="su-highlight-line"><div><strong>' + value + '</strong><small>' + heading +
        '</small></div><div class="su-highlight-tools">' + locate + tools + '</div></div>');
    }
    function rock(heading, target, ties, scope = "galaxyMax") {
      if (!target) return line(heading, L("无岩质天体", "No rocky bodies"));
      const system = preview.systems.find(s => s.starId === target.starId);
      const body = system.bodies.find(b => b.id === target.bodyId);
      const size = target.sizeMultiplier == null ? L("尺寸未知", "Unknown size") : target.sizeMultiplier + "×";
      const more = ties > 1 ? button("filter", L("查看全部 " + ties + " 颗", "View all " + ties), "link", scope) : "";
      line(heading + " · " + bodyLocation(system, body), size + " · " + typeName(target), target.starId, target.bodyId, more);
    }
    function moonParent() {
      const m = h.mostMoonsParent;
      if (!m) return line(name("MoonRich"), L("无直接卫星", "No direct moons"));
      const system = preview.systems.find(s => s.starId === m.starId);
      const parent = system.bodies.find(b => b.id === m.bodyId);
      line(L("直接卫星最多", "Most direct moons") + " · " + bodyLocation(system, parent),
        typeName(parent) + " · " + L(m.moonCount + " 颗卫星", m.moonCount + " moons"), m.starId, m.bodyId);
    }
    const k = matched(previewDraft);
    if (previewDraft.rogue) line(L("流浪出生星系", "Rogue starting system"), L("静止虚拟锚点 · 无日照", "Stationary virtual anchor · no sunlight"), h.birthStarId);
    else if (k === "VanillaEquivalent") line(name(k), L("原版星系布局", "Stock layout"), h.birthStarId);
    else if (k === "MoonRich") moonParent();
    else if (k === "MorePlanets") {
      const r = h.peripheralPrimaryRange;
      line(L("外围星系主行星范围", "Outer system primary range"), r.hasPeripheralSystems ?
        r.minPrimaries + "–" + r.maxPrimaries + L(" 颗（不含卫星）"," primaries (excluding moons)") : L("无外围星系","No outer systems"),r.maxPrimariesStarId);
    } else if (k === "Mixed") {
      const b = h.birthSummary;
      if (b) line(L("出生星系", "Starting system"), b.primaryCount + L(" 颗主行星 · ", " primaries · ") + b.moonCount +
        L(" 颗卫星", " moons"), b.starId, b.largestRocky?.bodyId);
    } else {
      if (k === "LargeWorlds" && !h.birthAndGalaxyLargestSame) rock(L("出生星系内最大岩质天体", "Largest rocky in the starting system"), h.birthLargestRocky, h.birthLargestRockyTieCount, "birthMax");
      rock(h.birthAndGalaxyLargestSame ? L("全银河最大岩质天体 · 出生星系也有", "Largest rocky in the galaxy · also in the starting system") :
        L("全银河最大岩质天体", "Largest rocky in the galaxy"), h.galaxyLargestRocky, h.galaxyLargestRockyTieCount);
      if (k !== "LargeWorlds") moonParent();
    }
    return card('<span class="su-target-icon">⌖</span> ' + L("当前种子亮点","Current seed highlights"), rows.join("") + orbitalIcon(), "su-highlights");
  }

  function distribution(systems) {
    const title = L("实际天体尺寸分布 · 倍率 / 数量", "Actual sizes · multiplier / count");
    const disclosure = button("expand", (expanded.has("sizeDistribution") ? "▾ " : "▸ ") + title, "link", "sizeDistribution",
      'aria-expanded="' + expanded.has("sizeDistribution") + '"');
    if (mode === "Simple" && !expanded.has("sizeDistribution")) return card("", disclosure);
    const groups = new Map();
    for (const s of systems) for (const b of s.bodies) {
      const label = typeName(b);
      if (!groups.has(label)) groups.set(label, new Map());
      const row = groups.get(label);
      row.set(b.sizeMultiplier, (row.get(b.sizeMultiplier) || 0) + 1);
    }
    const breakdown = Array.from(groups, ([label, row]) => '<div class="su-dist"><b>' + label + '</b><div>' +
      Array.from(row).sort(([a], [b]) => a-b).map(([size, count]) => pill((size == null ? "—" : size + "×") +
        ' <i>· ' + count + '</i>', size >= 4 ? "su-large" : size > 1 ? "ice" : "")).join("") + '</div></div>').join("");
    return card(mode === "Simple" ? "" : title, (mode === "Simple" ? disclosure : "") + breakdown);
  }

  function overviewFilters() {
    const filters = [["all",L("全部","All")], ...(preview.systems.some(s=>s.chart) ? [["multi",L("多星系","Multi-star")]] : []),
      ["large",L("大岩星 ≥ 3×","Rocky ≥ 3×")], ...(previewDraft.astro&&!previewDraft.rogue ? [["rare",L("保底稀矿","Rare reserves")]] : [])];
    if (filter !== "birthMax" && filter !== "galaxyMax" && !filters.some(([key]) => key === filter)) filter = "all";
    return '<div class="su-chips su-overview-filters">' + filters.map(([k,v])=>button("filter",v,selected(k===filter),k)).join("") + '</div>';
  }

  function overview() {
    const tied = filter === "birthMax" || filter === "galaxyMax";
    const tiles = [[preview.systems.length,L("星系","Systems")],[preview.terrestrialPrimaries,L("岩质主行星","Rocky primaries")],
      [preview.gasGiants,L("巨星","Giants")],[preview.moons,L("卫星","Moons")]];
    let items;
    if (tied) {
      const h = preview.highlights;
      const maximum = filter === "birthMax" ? h.birthLargestRocky : h.galaxyLargestRocky;
      items = preview.systems.filter(s => filter !== "birthMax" || s.starId === h.birthStarId).flatMap(s => s.bodies
        .filter(b => b.sizeCategory === "Rocky" && maximum?.sizeKnown && b.radius.toFixed(3) === maximum.radius.toFixed(3))
        .map(b => button("jump", '<b>' + bodyLocation(s,b) + '</b><span>' + typeName(b) + " · " + b.sizeMultiplier +
          '×</span><span>›</span>', "su-system su-match", s.starId + "/" + b.id))).join("");
    } else {
      items = preview.systems.filter(s => filter === "all" || (filter === "multi" ? s.chart : filter === "rare" ? s.hasRareReserve :
        s.bodies.some(b => b.sizeCategory === "Rocky" && b.sizeMultiplier >= 3))).map(s =>
        button("system", '<b>'+L("星系 ","System ")+s.starId+' · '+(esc(s.spectrum)||"—")+'</b><span>'+
          (s.starId===preview.highlights.birthStarId ? pill(L("出生","Birth"),"ice") : "")+'</span><small>'+
          L("岩质主行星 ","Rocky ")+s.rockyPrimaries+' · '+L("巨星 ","Giants ")+s.giants+' · '+L("卫星 ","Moons ")+s.moons+
          '</small><span>›</span>', "su-system", s.starId)).join("");
    }
    return card(L("银河总览","Galaxy overview"),'<div class="su-stats">'+tiles.map(([v,k])=>'<div><strong>'+v+'</strong><small>'+k+'</small></div>').join("")+
      '</div><div class="su-over-foot"><span>'+L("天体物理规则 · ","Astrophysical rules · ")+onoff(previewDraft.astro&&!previewDraft.rogue)+'</span>'+
      button("list", L("查看星系列表 ↓","Browse systems ↓"), "link")+'</div>')+distribution(preview.systems)+
      card(tied ? (filter === "birthMax" ? L("出生星系内全部最大岩质天体","Largest rocky bodies in the starting system") :
        L("全银河全部最大岩质天体","Largest rocky bodies in the galaxy")) : L("星系列表","Systems"),
      (items || '<p>'+L("没有符合当前筛选的天体。","No matching bodies.")+'</p>'), "", "su-system-list");
  }
  function groupLabel(group, chart) {
    const part = id => {
      if (chart.members[id-1]) return chart.members[id-1].label;
      const inner = chart.groups?.find(row => row.id === id);
      return inner ? "(" + groupLabel(inner, chart) + ")" : "—";
    };
    return part(group.leftId) + "–" + part(group.rightId);
  }

  function orbitChart(ch) {
    if (!ch?.members?.length) return "";
    const full = expanded.has("chartFull");
    const metrics=[["critical",L("临界轨道","Critical orbit"),ch.criticalAu,"#df969d"],["planet",L("最内行星轨道","Innermost planet"),ch.innermostAu,"#c1d6f0"],["dyson",L("戴森半径","Dyson range"),ch.dysonMaxAu,"#81cdbb"]];
    const stellarExtent = Math.max(.001, ...ch.members.flatMap(m => m.points.map(v=>Math.hypot(...v))));
    const extent = full ? Math.max(stellarExtent, ...metrics.map(m => m[2])) : stellarExtent;
    const sc=95/extent, x=v=>250+v[0]*sc, y=v=>110-v[1]*sc;
    const g=(key,content)=>`<g data-sa="legend" data-sv="${key}" tabindex="0" role="button" aria-label="${esc(legendTitle(key,ch))}" class="su-track ${legend===key?'on':''}">${content}</g>`;
    const rings=[.25,.5,.75,1].map(v=>'<circle cx="250" cy="110" r="'+v*95+'"/>').join("");
    const dysonValid = ch.dysonMaxAu > 0 && ch.dysonMaxAu >= ch.dysonMinAu;
    const inner = Math.max(0,ch.dysonMinAu), outer = Math.min(extent,ch.dysonMaxAu);
    const band = dysonValid && outer > inner ? g("dyson", `<circle cx="250" cy="110" r="${(inner+outer)*sc/2}" stroke="#69c6b8" stroke-width="${(outer-inner)*sc}" opacity=".16"/>`) : "";
    const limits = metrics.filter(m => m[2] > 0 && m[2] <= extent && (m[0] !== "dyson" || dysonValid));
    const bounds=limits.map(([key,,v,c])=>g(key,`<circle cx="250" cy="110" r="${v*sc}" stroke="${c}" stroke-dasharray="4 3"/>`)).join("");
    const tracks=ch.members.map((m,i)=>{
      if (!m.points.length) return "";
      const d=m.points.map((p,j)=>(j?"L":"M")+x(p).toFixed(2)+" "+y(p).toFixed(2)).join(" ");
      const px=x(m.points[0]),py=y(m.points[0]);
      const phaseLabel = full ? "" : `<text x="${px+6}" y="${py-5}" class="su-phase-name" fill="${colors[i]}">${esc(m.label)}</text>`;
      return g("star"+i,`<path d="${d}" stroke="transparent" stroke-width="8"/><path d="${d}" stroke="${colors[i]}" stroke-width="${legend==="star"+i?2.7:1.35}"/><rect x="${px-2.8}" y="${py-2.8}" width="5.6" height="5.6" transform="rotate(45 ${px} ${py})" fill="${colors[i]}"/>${phaseLabel}`);
    }).join("");
    const svg=`<svg class="su-orbit-chart" data-orbit-chart data-scope="${full?'system':'stellar'}" viewBox="0 0 500 220" role="group" aria-label="${L("恒星层级轨道图","Stellar hierarchy orbit chart")}"><g stroke="#4b7085" opacity=".45" fill="none">${rings}<path d="M14 110H486M250 6V214"/></g><g fill="none">${band}${bounds}${tracks}</g><path d="M244 110h12m-6-6v12" stroke="#dbeff3"/></svg>`;
    const groups=(ch.groups||[]).map(o=>button("legend", groupLabel(o,ch), selected(legend==="group"+o.id),"group"+o.id)).join("");
    const scope = '<div class="su-chart-scope">' + [[false,L("恒星轨道","Stellar orbits")],[true,L("全局范围","Full system")]]
      .map(([system,label])=>button("expand", label, selected(full===system), "chartFull", 'aria-pressed="'+(full===system)+'" '+(full===system?"disabled":""))).join("")+'</div>';
    return card(L("实际恒星层级与轨道","Resolved hierarchy & orbits"), scope+svg+'<p class="su-chart-scale">X–Z · ±'+fmt(extent,4)+' AU</p><div class="su-chart-legend">'+
      ch.members.map((m,i)=>button("legend",m.label+" · "+esc(spectrum(m.spectrum)),selected(legend==="star"+i),"star"+i,'style="--su-spectrum:'+colors[i]+'"')).join("")+
      groups+'</div><div class="su-chart-legend">'+metrics.map(([key,title,v,c])=>button("legend",key==="dyson"&&!dysonValid ? L("没有可用戴森半径","No usable Dyson radius") :
        title+" "+(key==="dyson"?fmt(ch.dysonMinAu)+"–":"")+fmt(v)+" AU",selected(legend===key),key,'style="--su-spectrum:'+c+'"')).join("")+
      '</div><p class="su-legend-text">'+(legend?legendTitle(legend,ch):L("十字为重心，菱形为开局相位。","The cross marks the barycenter and diamonds mark the starting phase."))+'</p>',"","su-chart");
  }
  function legendTitle(key,ch) {
    if(key.startsWith("group")){
      const o=ch.groups?.find(x=>x.id===Number(key.slice(5)));
      if(!o)return "";
      return groupLabel(o,ch)+" · "+fmt(o.separationAu)+" AU · "+fmt(o.periodSeconds,1)+" s · "+L("倾角 ","Tilt ")+fmt(o.inclinationDegrees)+"° · "+L("相位 ","Phase ")+fmt(o.phaseDegrees)+"°";
    }
    if(key.startsWith("star")){const m=ch.members[+key.slice(4)];return m?L("恒星 ","Star ")+m.label+" · "+esc(spectrum(m.spectrum))+" · "+L("半径 ","Radius ")+fmt(m.physicalRadiusAu,5)+" AU":"";}
    return ({critical:L("临界轨道","Critical orbit")+" · "+fmt(ch.criticalAu)+" AU",planet:L("最内侧主行星","Innermost primary")+" · "+fmt(ch.innermostAu)+" AU",dyson:ch.dysonMaxAu>0 && ch.dysonMaxAu>=ch.dysonMinAu ? L("戴森球半径范围","Dyson sphere radius")+" · "+fmt(ch.dysonMinAu)+"–"+fmt(ch.dysonMaxAu)+" AU" : L("当前布局没有可用的戴森半径区间。","This layout has no usable Dyson radius range.")})[key]||"";
  }

  function detail() {
    const s=preview.systems[systemIndex], targetSystem=target && target.starId===s.starId && !target.bodyId;
    const tag=pill(L("★ 目标","★ Target"),"hot su-target-tag");
    const anchor=previewDraft.rogue && s.starId===preview.highlights.birthStarId;
    const head=card("",'<div class="su-detail-head"><h3>'+L("星系 ","System ")+s.starId+" · "+(anchor?L("虚拟锚点","Virtual anchor"):esc(s.spectrum)+' <small>'+ (s.chart?s.chart.members.length:1)+L(" 星"," ★")+'</small>')+'</h3>'+(s.starId===preview.highlights.birthStarId?pill(L("出生","Birth"),"ice"):"")+(targetSystem?tag:"")+button("overview",L("← 返回总览","← Overview"),"link")+'</div>',targetSystem?"su-row-target":"","su-detail-head");
    const byOrbit = (a,b) => a.orbitIndex - b.orbitIndex;
    const ordered = s.bodies.filter(b=>!b.isMoon).sort(byOrbit).flatMap(parent =>
      [parent, ...s.bodies.filter(b => b.isMoon && b.parentId === parent.id).sort(byOrbit)]);
    const rows=ordered.map(b=>{
      const isTarget=target?.starId===s.starId && target?.bodyId===b.id;
      const origin = b.isMoon ? L("距父体","from parent") : anchor ? L("距锚点","from anchor") : s.chart ? L("距重心","from barycenter") : L("距恒星","from star");
      return `<tr data-body-id="${b.id}" class="${isTarget?'su-row-target ':''}${b.isMoon?'su-moon-row':''}"><td>${b.isMoon?'↳ ':''}${typeName(b)} ${b.orbitIndex}</td><td>${sizePill(b.sizeMultiplier)}</td><td>${fmt(b.orbitRadius)} AU<small>${origin}</small></td><td>${isTarget?tag:""}${b.isBirth?pill(L("出生","Birth"),"ice"):""}${b.moonCount?'<b>'+b.moonCount+L(" 颗卫星"," moons")+'</b>':""}<small>${L("资源类型 ","Resource types ")}${b.resourceCount??"—"} · ${L("稀矿簇目标 ","Rare cluster targets ")}${b.rareVeinCount??"—"}</small>${!b.isGas?'<small>'+L("风能 ","Wind ")+fmt(b.windStrength*100,1)+'% · '+L("太阳能 ","Solar ")+fmt(b.solarMultiplier*100,1)+'%</small>':""}</td></tr>`;
    }).join("");
    const capacity=s.sampledParentCapacity;
    const capLine=capacity?'<p>'+L("本系单个父体卫星上限 · 岩质 ","Moon cap per parent · rocky ")+capacity.rocky+L(" / 巨星 "," / giant ")+capacity.giant+'</p>':"";
    return head+orbitChart(s.chart)+card(L("行星天体 · ","Planetary bodies · ")+s.bodies.length,capLine+'<table class="su-table"><thead><tr>'+[L("天体 / 轨道","Body / orbit"),L("尺寸","Size"),L("轨道距离","Distance from"),L("详情","Details")].map(x=>'<th>'+x+'</th>').join("")+'</tr></thead><tbody>'+rows+'</tbody></table>',"su-bodies");
  }
  function previewPane() {
    const stale=!!(invalid||failed||pending||reviewState==="dyson"||reviewState==="combat");
    const notice=stale?'<div class="su-stale-note" role="status">'+(pending?L("正在更新预览…","Updating preview…"):L("预览已过期","Preview out of date"))+(preview?" · "+L("上次有效结果","Last valid result")+" · "+L("种子 ","Seed ")+preview.seed:"")+(failed?button("retry",L("重试预览","Retry preview"),"warning"):"")+'</div>':"";
    if(!preview)return '<div class="su-right">'+notice+'</div>';
    systemIndex=Math.min(preview.systems.length-1,Math.max(0,systemIndex));
    const navigation = `<div class="su-preview-navigation"><div class="su-switcher">${button("overview",L("全银河概览","Galaxy overview"),selected(subview==="overview"))}${button("detail",L("星系详情","System detail")+" · "+(systemIndex+1)+" / "+preview.systems.length,selected(subview==="detail"))}${button("prev","‹","","",'aria-label="'+L("上一星系","Previous system")+'" '+(systemIndex===0?"disabled":""))}${button("next","›","","",'aria-label="'+L("下一星系","Next system")+'" '+(systemIndex===preview.systems.length-1?"disabled":""))}</div>${subview==="overview"?overviewFilters():""}</div>`;
    return `<div class="su-right ${stale?"su-stale":""}">${notice}${subview==="overview"?highlights():""}${navigation}<div class="su-scroll su-right-body">${subview==="overview"?overview():detail()}</div></div>`;
  }
  function header() {
    const modeButtons=["Simple","Expert","Master"].map(m=>button("mode",modeName(m),selected(mode===m),m,draft.rogue&&m!=="Simple"?"disabled":"")).join("");
    const title=profiles?L("用户配置","User profiles"):L("新星系配置","New Galaxy");
    return `<header class="su-header"><div class="su-heading"><i></i><h2>TITAN WORLDS <em>·</em> ${title}</h2></div>${profiles?"":'<nav class="su-modes" aria-label="'+L("编辑模式","Editor mode")+'">'+modeButtons+'</nav>'}<div class="su-header-actions">${loadedProfile?pill(esc(profileTitle(loadedProfile)),"ice su-active-profile"):""}${profiles?button("edit",L("← 返回编辑","← Back to editor")):button("profiles",L("用户配置","Profiles"))}${button("back",L("关闭面板","Close panel"))}</div></header>`;
  }
  const blockedReview=()=>["legacy","combat","dyson"].includes(reviewState);
  const canStart=()=>!invalid&&!pending&&!failed&&!profiles&&!confirmAction&&!blockedReview()&&!!preview;
  function footer() {
    const status=profiles?L("用户配置","User profiles"):invalid?L("输入校验未通过","Invalid settings"):failed?L("预览失败","Preview failed"):pending?L("等待输入结束…","Waiting for edits…"):blockedReview()?L("开局设置待处理","Settings need attention"):L("预览就绪","Preview ready");
    const summary=profiles?L("返回编辑即可预览当前草稿并开局。","Return to the editor to preview your draft and start."):invalid?L("修正标出的设置后可开始新游戏。","Correct the highlighted setting to start."):failed?L("可以重试当前设置。","Retry the current settings."):preview?L(preview.systems.length+" 个星系 · "+preview.totalBodies+" 个天体",preview.systems.length+" systems · "+preview.totalBodies+" bodies"):"";
    return `<footer class="su-footer ${invalid?'invalid':failed?'failed':''}"><div class="su-status" role="status"><strong><i></i>${status}</strong><span>${esc(summary)}</span>${simulated&&!profiles&&!invalid&&!failed&&!pending?'<small>'+L("动态模拟预览","Simulated live preview")+'</small>':""}</div>${button("start",L("开始新游戏 ▶","Start new game ▶"),"su-launch","","id=\"su-start\" "+(canStart()?"":"disabled"))}</footer>`;
  }
  function confirmBar() {
    if(!confirmAction)return "";
    const messages={
      template:["替换已修改的出生星系模板？","Replace the edited starting system template?"],
      preset:["应用预设会替换当前自定义数量与权重。继续？","Replace the custom counts and weights with this preset?"],
      scenario:["切换演示场景会替换当前草稿。继续？","Replace the current draft with this scenario?"],
      load:["将所选配置载入并替换当前草稿？","Replace the current draft with the selected profile?"],
      import:["用导入的配置替换当前草稿？","Replace the current draft with the imported profile?"],
      rename:["将所选配置重命名？","Rename the selected profile?"],
      overwrite:["覆盖同名用户配置？","Overwrite the existing profile?"],
      remove:["删除选中的用户配置？","Delete the selected user profile?"]
    };
    const yes=confirmAction.type==="remove"?L("确认删除","Delete profile"):confirmAction.type==="rename"?L("确认重命名","Rename"):L("确认替换","Replace");
    return '<div class="su-confirm" role="alert"><span>'+L(...messages[confirmAction.type])+'</span>'+button("cancel",L("保留当前内容","Keep current"),"primary")+button("confirm",yes,"warning")+'</div>';
  }
  function scenarioNotice(){
    if(!blockedReview())return "";
    const message=reviewState==="legacy"?L("检测到旧版全局配置选择。请决定本局是否使用当前草稿。","An older global profile is selected. Choose whether to use this draft for this game."):
      reviewState==="combat"?L("此旧版中心多星契约仅支持和平模式。请在原版黑雾设置中关闭黑雾。","This older central multi-star contract requires peace mode. Disable Dark Fog in the game's settings."):
      L("当前布局没有可用的戴森半径区间。请缩短恒星间距，或将最内行星移远。","There is no usable Dyson radius interval. Reduce stellar spacing or move the innermost planet outward.");
    const action=reviewState==="legacy"?button("resolveReview",L("仅本局忽略旧选择","Ignore old selection for this game")):
      reviewState==="combat"?button("resolveReview",L("演示切换至和平模式","Simulate switching to peace mode")):button("restoreOrbit",L("恢复实测四星模板","Restore recorded quadruple template"));
    return card(L("开局条件 · 场景演示","Start conditions · review scenario"),'<p>'+message+'</p>'+action,"su-warning-card");
  }
  const context = () => ({mode:profiles?"Profiles":mode,preset:draft?.preset,seed:draft?.seed,view:closed?"closed":profiles?"profiles":subview,systemId:preview?.systems?.[systemIndex]?.starId??null,targetId:target?.bodyId??null});
  function updateSize() {
    if(!host || !host.offsetWidth || !host.offsetHeight)return;
    const w=host.clientWidth,h=host.clientHeight;
    const scale=Math.min(Math.max(1,h/1080),(w-24)/1180,(h-24)/760);
    host.style.setProperty("--su-scale",scale);
    const width=Math.min(1480,(w-24)/scale);
    host.style.setProperty("--su-w",width+"px");
    host.style.setProperty("--su-weight-columns",width>=1420?9:5);
    host.style.setProperty("--su-h",Math.min(920,(h-24)/scale)+"px");
  }
  function scrollToItem(selector) {
    const node=host.querySelector(selector),pane=node?.closest(".su-scroll");
    if(!node||!pane)return;
    const scale=pane.getBoundingClientRect().height/pane.offsetHeight || 1;
    const top=(node.getBoundingClientRect().top-pane.getBoundingClientRect().top)/scale;
    pane.scrollTo({top:pane.scrollTop+top-6,behavior:window.matchMedia("(prefers-reduced-motion: reduce)").matches?"instant":"smooth"});
  }
  function resetScroll(left=true,right=true){pendingScroll={left:left?0:null,right:right?0:null};}
  function render(focusPath,selection) {
    if(!host)return;
    const active=document.activeElement;
    const restoreAction=host.contains(active)?active.dataset.sa:null,restoreValue=active?.dataset.sv,restorePath=active?.dataset.path;
    if(!focusPath && host.contains(active) && active.matches("input[data-path]")){
      focusPath=active.dataset.path;selection=[active.selectionStart,active.selectionEnd];
    }
    const left=host.querySelector(".su-left")?.scrollTop||0,right=host.querySelector(".su-right-body")?.scrollTop||0;
    const requested=pendingScroll;pendingScroll=null;
    refreshData();
    if(closed) {
      host.innerHTML='<div class="su-closed">'+button("reopen","TITAN WORLDS · "+L("打开配置","Open setup"),"primary")+'</div>'; hooks.onContext?.(context());return;
    }
    const panes=profiles?profilePanes():`<div class="su-split"><div class="su-scroll su-left">${scenarioNotice()}${mode==="Master"?master():mode==="Expert"?expert():simple()}</div>${previewPane()}</div>`;
    host.innerHTML=`<div class="su-scrim"></div><section class="su-window" aria-label="Titan Worlds · ${L("新星系配置","New Galaxy")}">${header()}${panes}${confirmBar()}${footer()}</section>`;
    updateSize();
    const leftPane=host.querySelector(".su-left"),rightPane=host.querySelector(".su-right-body");
    if(leftPane)leftPane.scrollTop=requested?.left??left;
    if(rightPane)rightPane.scrollTop=requested?.right??right;
    if(focusPath){
      const field=host.querySelector('input[data-path="'+focusPath+'"]');
      if(field){field.focus({preventScroll:true});if(selection)field.setSelectionRange(...selection);}
    } else if(confirmAction&&!active?.closest(".su-confirm"))host.querySelector('.su-confirm [data-sa="cancel"]')?.focus({preventScroll:true});
    else if(restoreAction)Array.from(host.querySelectorAll('[data-sa]')).find(el=>el.dataset.sa===restoreAction&&el.dataset.sv===restoreValue&&el.dataset.path===restorePath)?.focus({preventScroll:true});
    if(requested?.selector)scrollToItem(requested.selector);
    hooks.onContext?.(context());
  }
  function clearTarget(){target=null;legend="";}
  function clearDraftFlags(){confirmAction=null;loadedProfile="";failed=false;clearTarget();}
  function applyPreset(key) {
    const keepAstro=draft.preset==="VanillaEquivalent"?true:draft.astro;
    draft=make(key,draft.seed,draft.stars,draft.orderParentSizes);if(key!=="VanillaEquivalent")draft.astro=keepAstro;
    if(mode==="Master")mode="Simple";previousPreset=key;
    clearDraftFlags();systemIndex=0;subview="overview";filter="all";resetScroll(false,true);
  }
  function switchMode(next) {
    if(draft.rogue && next!=="Simple")return;
    profiles=false;confirmAction=null;mode=next;subview="overview";systemIndex=0;filter="all";clearTarget();
    if(next==="Master"&&draft.preset!=="Master"){
      const old=draft;previousPreset=old.preset;
      draft=inactiveMaster?cp(inactiveMaster):{...make("Master",old.seed,old.stars),...template(1)};
      draft.orderParentSizes=old.orderParentSizes;
      draft.seed=old.seed;draft.stars=old.stars;draft.astro=old.preset==="VanillaEquivalent"?true:old.astro;
      if(old.preset!=="VanillaEquivalent")draft.layout=old.layout;
      member=Math.min(member,draft.members.length-1);group=Math.min(group,Math.max(0,draft.groups.length-1));
      clearDraftFlags();
    } else if(next!=="Master" && draft.preset==="Master") {
      inactiveMaster=cp(draft);
      const old=draft; draft=make(previousPreset,old.seed,old.stars,old.orderParentSizes);
      draft.layout=old.layout;draft.astro=old.astro;
      clearDraftFlags();
    }
    resetScroll();
  }
  function jump(id,body) {
    const i=preview?.systems.findIndex(s=>s.starId===+id);
    if(i==null||i<0)return;
    systemIndex=i;subview="detail";legend="";target={starId:+id,bodyId:+body||null};
    pendingScroll={right:0,selector:body?'[data-body-id="'+Number(body)+'"]':"#su-detail-head"};
  }
  function changeNumber(path,raw) {
    const previous=get(path),parts=path.split(".");
    const val=String(raw).trim()===""?"":Number.isFinite(Number(raw))?Number(raw):String(raw);
    if(parts.length===3 && ["min","max"].includes(parts[2])){
      const q=get(parts.slice(0,2).join(".")),which=parts[2],oldMin=q.min,oldMax=q.max,oldWeights=q.weights.slice(),fixed=oldMin===oldMax&&!parts[1].endsWith("Range");
      q[which]=val;
      if(fixed&&which==="min")q.max=val;
      if(validN(q.min,0,31) && validN(q.max,q.min,31))q.weights=Array.from({length:q.max-q.min+1},(_,i)=>oldWeights[q.min+i-oldMin]??1);
    }else set(path,val);
    if(previous!==val){clearDraftFlags();waitForPreview();if(path==="seed"||path==="stars"){systemIndex=0;subview="overview";resetScroll(false,true);}}
  }
  function saveCurrent(id) {
    const title=profileName.trim();if(!title||validation()||draft.rogue)return;
    const item={id:id||"user-"+Date.now().toString(36)+"-"+Math.random().toString(36).slice(2,6),title,mode,draft:cp(draft),updated:Date.now()};
    const index=saved.findIndex(p=>p.id===item.id);
    if(index>=0)saved[index]=item;else saved.push(item);
    profileChoice=item.id;loadedProfile=item.id;profileName="";persistProfiles();remember();hooks.onToast?.(L("配置已保存","Profile saved"));
  }
  function replaceTemplate(n) {
    Object.assign(draft,template(n));member=0;group=0;clearDraftFlags();systemIndex=0;subview="detail";resetScroll(false,true);
  }
  function loadIntoEditor(item) {
    stopPending();draft=cp(item.draft);mode=item.mode;profiles=false;clearDraftFlags();loadedProfile=item.id||"";
    previousPreset=mode==="Master"?"LargeWorlds":draft.preset;inactiveMaster=null;reviewState="";
    systemIndex=member=group=0;subview="overview";filter="all";resetScroll();remember();
  }
  async function transferProfile(action) {
    const issue={
      legacy:["此编辑器暂不转换旧版尺寸。原配置与当前草稿均已保留。","The current editor cannot convert older size rules. Your profile and draft are preserved."],
      simulation:["加权父体容量仅用于浏览器模拟。改为固定容量后可导出游戏配置。","Weighted parent capacities are browser-only. Use fixed capacities to export a game profile."],
      unsupported:["此配置含有评审页无法完整保留的版本或参数。请在游戏中打开。","This profile contains a version or fields the review site cannot preserve. Open it in-game."],
      invalid:["配置 JSON 格式或数值无效。请粘贴完整的游戏配置。","Invalid profile format or values. Paste a complete game profile."]
    };
    const actionDraft=draft;
    try {
      if(action==="exportJson"){
        jsonText=JSON.stringify(window.TWProfileJson.encode(draft,mode),null,2);
        try{await navigator.clipboard.writeText(jsonText);transferNotice=L("配置 JSON 已复制。","Profile JSON copied.");}
        catch{transferNotice=L("配置已显示在文本框中，可全选复制。","The JSON is in the text box. Select all and copy it.");}
      }else{
        let raw=jsonText;
        if(!raw.trim()){
          try{raw=await navigator.clipboard.readText();}
          catch{transferNotice=L("请将配置 JSON 粘贴到文本框，再点导入。","Paste the profile into the text box, then import.");render();return;}
        }
        if(!profiles||actionDraft!==draft)return;
        const item=window.TWProfileJson.decode(raw,make,template,validation);
        item.draft.preset=matched(item.draft)||item.draft.preset;
        confirmAction={type:"import",value:item};
        transferNotice="";
      }
    }catch(e){transferNotice=L(...(issue[e.message]||issue.invalid));}
    render();
  }
  function click(e) {
    const el=e.target.closest("[data-sa]");if(!el||!host.contains(el)||el.disabled)return;
    const action=el.dataset.sa,v=el.dataset.sv;
    switch(action){
      case "mode":switchMode(v);break;
      case "profiles":profiles=!profiles;profileChoice="draft";confirmAction=null;resetScroll();break;
      case "edit":profiles=false;confirmAction=null;resetScroll();break;
      case "back":closed=true;profiles=false;confirmAction=null;resetScroll();break;
      case "reopen":closed=false;break;
      case "preset":
        if(matched()===v)break;
        if(!matched())confirmAction={type:"preset",value:v};else applyPreset(v);
        break;
      case "advanced":advanced=!advanced;break;
      case "detailed":detailed=!detailed;break;
      case "random":{const source=new Uint32Array(1);window.crypto.getRandomValues(source);changeNumber("seed",source[0]%100000000);break;}
      case "toggle":set(v,!get(v));clearDraftFlags();if(v==="rogue"){mode="Simple";systemIndex=0;subview="overview";}break;
      case "step":{
        const path=el.dataset.path, input=el.parentElement.querySelector("input"), value=Number(get(path)),step=Number(input.dataset.step);
        changeNumber(path,+Math.min(+input.dataset.max,Math.max(+input.dataset.min,(Number.isFinite(value)?value:0)+Number(v)*step)).toFixed(4));break;
      }
      case "countMode":{
        const [path,style]=v.split(":"),key=path.split(".")[1],[lo,hi]=limits[key],p=get(path);
        if(style==="fixed"){const fixed=Math.min(hi,Math.max(lo,Number(p.min)||lo));set(path,weights(fixed,fixed));}
        else if(p.min===p.max){const min=Math.min(p.min,hi-1);set(path,weights(min,Math.min(hi,min+3)));}
        clearDraftFlags();break;
      }
      case "capacity":{
        const [base,style]=v.split(":"),path=base+"Range",range=get(path);
        if(style==="fixed"){const [scope,key]=path.split(".");delete draft[scope][key];}
        else if(!range){const n=get(base);set(path,weights(Math.max(0,n-1),Math.min(8,n+1)));}
        clearDraftFlags();break;
      }
      case "expand":if(expanded.has(v))expanded.delete(v);else expanded.add(v);break;
      case "template":{
        if(+v===draft.multiplicity)break;
        const base=template(draft.multiplicity),custom=!eq(base.groups,draft.groups)||!eq(base.members,draft.members)||base.autoFit!==draft.autoFit||!eq(draft.birth,make("Master").birth);
        if(custom)confirmAction={type:"template",value:+v};else replaceTemplate(+v);break;
      }
      case "member":member=+v;break;
      case "group":group=+v;break;
      case "fit":draft.autoFit=v==="auto";clearDraftFlags();break;
      case "spectrum":if(member){draft.members[member]=v;clearDraftFlags();}break;
      case "browse":profileChoice=v;confirmAction=null;resetScroll(false,true);break;
      case "loadProfile":confirmAction={type:"load",value:browsed()};break;
      case "exportJson":case "importJson":transferProfile(action);return;
      case "renameProfile":{
        const item=saved.find(p=>p.id===profileChoice),title=profileName.trim();
        if(!item)break;
        if(!title||saved.some(p=>p!==item&&profileTitle(p.id)===title)){hooks.onToast?.(L("请输入未被使用的新名称。","Enter a new, unused name."));break;}
        confirmAction={type:"rename",value:item.id,title};break;
      }
      case "resolveReview":reviewState="";break;
      case "restoreOrbit":scenario("master");return;
      case "removeProfile":confirmAction={type:"remove",value:profileChoice};break;
      case "saveProfile":{const old=saved.find(p=>profileTitle(p.id)===profileName.trim());if(old)confirmAction={type:"overwrite",value:old.id};else saveCurrent();break;}
      case "confirm":{
        const a=confirmAction;confirmAction=null;if(!a)break;
        if(a.type==="template")replaceTemplate(a.value);
        if(a.type==="preset")applyPreset(a.value);
        if(a.type==="scenario"){openScenario(a.value);return;}
        if(a.type==="load"||a.type==="import"){loadIntoEditor(a.value);hooks.onToast?.(L("已载入当前草稿。","Loaded into the current draft."));}
        if(a.type==="overwrite")saveCurrent(a.value);
        if(a.type==="rename"){const item=saved.find(p=>p.id===a.value);if(item){item.title=a.title;item.updated=Date.now();profileName="";persistProfiles();hooks.onToast?.(L("配置已重命名。","Profile renamed."));}}
        if(a.type==="remove"){saved=saved.filter(s=>s.id!==a.value);if(loadedProfile===a.value)loadedProfile="";profileChoice="draft";persistProfiles();hooks.onToast?.(L("配置已删除，当前草稿仍保留。","Profile deleted. The draft is retained."));}
        break;
      }
      case "cancel":confirmAction=null;break;
      case "detail":subview="detail";clearTarget();resetScroll(false,true);break;
      case "overview":subview="overview";clearTarget();resetScroll(false,true);break;
      case "jump":{const [star,body]=v.split("/");jump(star,body);break;}
      case "system":systemIndex=preview.systems.findIndex(s=>s.starId===+v);subview="detail";clearTarget();resetScroll(false,true);break;
      case "prev":case "next":systemIndex+=action==="prev"?-1:1;subview="detail";clearTarget();resetScroll(false,true);break;
      case "list":scrollToItem("#su-system-list");return;
      case "filter":filter=v;pendingScroll={selector:"#su-system-list"};break;
      case "legend":legend=legend===v?"":v;break;
      case "retry":failed=false;previewKey=null;break;
      case "start":
        if(canStart()){closed=true;hooks.onToast?.(L("开局设置已交给游戏目标选择流程（网页演示到此结束）。","Settings handed to the game's goal-selection flow (end of browser demo)."));}
        break;
      default:return;
    }
    render();
  }
  function input(e) {
    const el=e.target;
    if(el.id==="su-json"){jsonText=el.value;return;}
    if(el.hasAttribute("data-profile-name")){profileName=el.value;const save=host.querySelector("#su-save-profile");if(save)save.disabled=!profileName.trim()||!!invalid||draft.rogue;return;}
    if(el.dataset.slider){
      changeNumber(el.dataset.slider,el.value);
      const field=host.querySelector('input[data-path="'+el.dataset.slider+'"]');if(field)field.value=el.value;
      return;
    }
    if(!el.dataset.path||el.tagName!=="INPUT")return;
    const caret=[el.selectionStart,el.selectionEnd];
    if(el.dataset.path==="seed")el.value=el.value.replace(/[^0-9]/g,"").slice(0,8);
    changeNumber(el.dataset.path,el.value);
    if(el.value.endsWith(".")||el.value==="-"||el.value==="-."){set(el.dataset.path,el.value);}
    render(el.dataset.path,caret);
  }
  let drag=null;
  function dragValue(e) {
    if(!drag)return;
    const ratio=Math.max(0,Math.min(1,(drag.bottom-e.clientY)/drag.height));
    drag.value=Math.round(ratio*drag.peak);
    const bar=drag.bar;bar.firstElementChild.style.height=(drag.value/drag.peak*100)+"%";
    const el=bar.parentElement.querySelector("input");if(el)el.value=drag.value;
  }
  function scenario(id) {
    if(!id)return;
    if(dirty()&&!["profiles","json"].includes(id)){
      closed=false;confirmAction={type:"scenario",value:id};render();return;
    }
    openScenario(id);
  }
  function openScenario(id) {
    stopPending();closed=profiles=failed=false;confirmAction=null;
    if(id==="profiles"||id==="json"){
      profiles=true;profileChoice="draft";resetScroll();if(id==="json")pendingScroll.selector="#su-transfer";
    } else {
      reviewState="";clearTarget();systemIndex=member=group=0;filter="all";subview="overview";advanced=detailed=false;expanded.clear();
      const masterView=["master","combat","dyson"].includes(id);
      draft=make(masterView?"Master":"LargeWorlds",id==="alternate"?12345678:24681357);loadedProfile="";inactiveMaster=null;previousPreset="LargeWorlds";
      mode=masterView?"Master":id==="expert"?"Expert":"Simple";resetScroll();
      refreshData();
      if(id==="jump"){const r=preview.highlights.galaxyLargestRocky;if(r)jump(r.starId,r.bodyId);}
      if(id==="expert")pendingScroll={left:0,right:0,selector:"#su-weights-layout"};
      if(masterView){detailed=true;member=1;subview="detail";pendingScroll={left:0,right:0,selector:"#su-chart"};}
      if(id==="invalid")draft.seed="";
      if(id==="failure")failed=true;
      if(id==="rogue"){draft.rogue=true;advanced=true;}
      if(id==="loading")waitForPreview(1200);
      if(["legacy","combat","dyson"].includes(id)){reviewState=id;pendingScroll={left:0,right:0};}
      if(id==="dyson"){group=draft.groups.length-1;draft.groups[group].separation=16;}
      remember();
    }
    hooks.onScenario?.(id);render();
  }
  function mount(node,options={}) {
    host=node;hooks=options;lang=options.lang||"zh";draft=make("LargeWorlds");remember();saved=readProfiles();
    host.addEventListener("click",click);host.addEventListener("input",input);
    host.addEventListener("change",e=>{if(e.target.dataset.slider)render();});
    host.addEventListener("pointerdown",e=>{
      const bar=e.target.closest("[data-weight-path]");if(!bar || e.button!==0)return;
      const rect=bar.getBoundingClientRect();drag={bar,path:bar.dataset.weightPath,bottom:rect.bottom,height:rect.height,peak:Number(bar.dataset.peak)};
      bar.setPointerCapture(e.pointerId);dragValue(e);e.preventDefault();
    });
    host.addEventListener("pointermove",e=>{if(drag)dragValue(e);});
    host.addEventListener("pointerup",e=>{if(drag){dragValue(e);changeNumber(drag.path,drag.value);drag=null;render();}});
    host.addEventListener("pointercancel",()=>{if(drag){drag=null;render();}});
    host.addEventListener("keydown",e=>{
      if(e.key==="Escape"){if(confirmAction)confirmAction=null;else if(profiles)profiles=false;else return;e.preventDefault();render();}
      const track=e.target.closest("g[data-sa]");if(track&&["Enter"," "].includes(e.key)){e.preventDefault();click(e);}
      if(e.target.matches("[data-weight-path]")&&["ArrowUp","ArrowDown","Home","End"].includes(e.key)){
        const path=e.target.dataset.weightPath;
        changeNumber(path,e.key==="Home"?0:e.key==="End"?1000:Math.min(1000,Math.max(0,get(path)+(e.key==="ArrowUp"?1:-1))));
        e.preventDefault();render();host.querySelector('[data-weight-path="'+path+'"]')?.focus({preventScroll:true});
      }
    });
    new ResizeObserver(updateSize).observe(host);render();
  }
  return {mount,scenario,context,redraw:render,setLanguage(value){lang=value;render();}};
})();

/* Planet-detail sample scene. All map pixels and symbols are generated locally. */
(() => {
  'use strict';

  const samples = [
    {name:['仙女座 γ - 3 号星','Gamma Andromedae III'], label:['出生卫星','Birth moon'], type:['地中海','Mediterranean'], mult:1, moon:true, parent:2, orbit:.086, wind:100, solar:116, build:63.5, period:1518, spin:717, angles:['8° 4′','161° 32′','86° 35′'], color:[68,207,189]},
    {name:['半人马座 α - 2 号星','Alpha Centauri II'], label:['岩星','Rocky world'], type:['海洋丛林','Oceanic jungle'], mult:2.5, orbit:1.46, wind:142, solar:99, build:71.8, period:5480, spin:729, angles:['4° 18′','12° 6′','14° 35′'], color:[78,175,201]},
    {name:['张宿五 - 5 号星','Upsilon¹ Hydrae V'], label:['大型岩质主行星','Large rocky primary'], type:['灰烬冻土','Ashen gelisol'], mult:5, orbit:1.587, wind:64, solar:43, build:100, period:14372, spin:534, angles:['5° 37′','114° 42′','15° 36′'], color:[148,162,179]},
    {name:['天鹅座 X - 1 号星','Cygnus X I'], label:['气态巨星','Gas giant'], type:['气态巨星','Gas giant'], mult:3, gas:true, orbit:3.25, wind:null, solar:68, build:0, period:8291, spin:376, angles:['2° 3′','228° 14′','22° 51′'], color:[233,166,110]},
    {name:['北半球超长名称观测天体-0987','Northern Hemisphere Long-Name Survey Body-0987'], label:['截断防遮挡测试','Name truncation test'], type:['戈壁','Gobi'], mult:4.5, orbit:2.37, wind:156, solar:82, build:98.4, period:6256, spin:680, angles:['6° 21′','198° 0′','18° 20′'], color:[186,161,139]}
  ];
  const tabs = [['基础信息','Basic info'],['航路','Routes'],['星球描述','Description'],['备忘录','Memo']];
  const widths = [240,340,280,300];
  const symbols = {
    globe:'<circle cx="12" cy="12" r="8.2"/><ellipse cx="12" cy="12" rx="3.5" ry="8.2"/><path d="M4 12h16m-14-4c3 2 9 2 12 0m-12 8c3-2 9-2 12 0"/>',
    planet:'<circle cx="15" cy="14" r="7" fill="currentColor" stroke="none"/><circle cx="6.3" cy="6.7" r="2.7" fill="currentColor" stroke="none"/><path d="M1.5 17q1-4.8 3.4-7m4-5q3.2-2.2 7.1-2.8"/>',
    orbit:'<ellipse cx="12" cy="12" rx="10" ry="5.4" transform="rotate(-27 12 12)"/><circle cx="12" cy="12" r="2.2" fill="currentColor" stroke="none"/>',
    wind:'<path d="M12 12c-3-4-2-8 0-9 3 1 4 6 0 9zm0 0c5-2 8 1 8 4-3 2-7 0-8-4zm0 0c0 5-4 8-7 7-1-3 2-6 7-7z"/><circle cx="12" cy="12" r="1.4" fill="currentColor"/>',
    light:'<circle cx="12" cy="12" r="4.5"/><path d="M12 1v3m0 16v3M1 12h3m16 0h3M4 4l2.1 2.1m11.8 11.8L20 20M4 20l2.1-2.1M18 6l2-2"/>',
    drop:'<path d="M12 2C10 7 5 12 5 16a7 7 0 0 0 14 0c0-4-5-9-7-14z"/>',
    ground:'<path d="M2 20h20M5 16l4-6 3 3 3-6 5 9"/><circle cx="6" cy="6" r="1.5"/>',
    angle:'<path d="M20 18H3l16-12M10 13q4 1 5 5"/>',
    down:'<path d="m5 9 7 7 7-7"/>',
    inspect:'<circle cx="10" cy="10" r="6"/><path d="m15 15 5 5M7 10h6m-3-3v6"/>',
    data:'<path d="M2 12h5l3-7 4 14 3-7h5"/>'
  };
  const icon = (id) => '<svg class="bp-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">'+symbols[id]+'</svg>';
  const langIndex = () => language === 'en' ? 1 : 0;
  const t = (zh,en) => langIndex() ? en : zh;
  const local = (pair) => pair[langIndex()];
  let host, scene, observer, map, language = 'zh', selected = 0, currentTab = 0, editing = false;
  const overrides = Array(samples.length).fill('');
  const memos = Array(samples.length).fill('');
  const el = (selector) => scene.querySelector(selector);
  const sample = () => samples[selected];
  const name = () => overrides[selected] || local(sample().name);
  const radius = () => (sample().gas ? 800 : 200) * sample().mult;
  const category = () => sample().gas ? t('气态巨星','Gas giant') : t('岩质星球','Rocky world');
  const tooltip = () => t(category()+' · '+sample().mult+'×（有效半径 '+radius()+' m）',category()+' · '+sample().mult+'× (effective radius '+radius()+' m)');

  function mount(container, locale) {
    unmount();
    host = container;
    language = locale;
    host.innerHTML = '<section class="bp-scene"><canvas class="bp-map" aria-hidden="true"></canvas><div class="bp-map-heading"></div><section class="bp-dock"><div class="bp-tabs" role="tablist"></div><div class="bp-panel"><div class="bp-title-line">'+icon('planet')+'<div class="bp-name-slot"><button class="bp-name" id="badge-name" type="button"></button><input class="bp-edit" id="badge-name-input" type="text" hidden maxlength="160" spellcheck="false"><button class="bp-size" id="planet-size-badge" type="button" aria-describedby="badge-tip"></button></div></div><p class="bp-type"></p><div class="bp-content" role="tabpanel"></div></div><div class="bp-tip" role="tooltip" id="badge-tip" hidden><strong></strong><span></span></div></section><div class="bp-target-tag"><span class="bp-target-dot"></span><span class="bp-map-name"></span></div><div class="bp-inspector"><label class="bp-target-label" for="badge-target"></label><div class="bp-select-wrap"><select id="badge-target"></select>'+icon('down')+'</div></div><section class="bp-telemetry"><h3></h3><dl><div><dt>nameInput.offsetMax</dt><dd id="badge-offset"></dd></div><div><dt>badgeVisible</dt><dd id="badge-visible"></dd></div><div><dt>overrideName</dt><dd id="badge-override"></dd></div></dl></section></section>';
    scene = host.firstElementChild;
    scene.addEventListener('click', onClick);
    el('#badge-target').addEventListener('change', e => {
      selected = Number(e.target.value);
      editing = false;
      paint();
      map.setSample(selected);
    });
    const field = el('.bp-edit');
    field.addEventListener('blur', () => finishName(true));
    field.addEventListener('keydown', event => {
      if (event.isComposing) return;
      if (event.key === 'Enter' || event.key === 'Escape') {
        event.preventDefault();
        finishName(event.key === 'Enter');
        el('.bp-name').focus();
      }
    });
    const badge = el('.bp-size');
    badge.addEventListener('pointerenter', showTip);
    badge.addEventListener('pointerleave', hideTip);
    badge.addEventListener('focus', showTip);
    badge.addEventListener('blur', hideTip);
    badge.addEventListener('keydown', event => { if (event.key === 'Escape') hideTip(); });
    observer = new ResizeObserver(() => { if (scene) { telemetry(); if (!el('.bp-tip').hidden) showTip(); } });
    observer.observe(el('.bp-name-slot'));
    paint();
    map = createMap(el('canvas'), selected);
  }

  function paint() {
    const s = sample();
    scene.setAttribute('aria-label', t('局内行星尺寸徽章','In-game planet size badge'));
    el('.bp-map-heading').innerHTML = icon('globe')+'<span>'+t('星图','Starmap')+'</span>';
    el('.bp-inspector label').innerHTML = icon('inspect')+t('评审样本 · 观测目标','Review sample · Observation target');
    el('select').replaceChildren(...samples.map((p,i) => {
      const option = document.createElement('option');
      option.value = i;
      const detail = i === 0 ? local(p.label)+' '+p.mult+'×' : p.mult+'× '+local(p.label);
      option.textContent = local(p.name)+' · '+detail;
      option.selected = i === selected;
      return option;
    }));
    el('.bp-telemetry h3').innerHTML = icon('data')+t('仅供评审 · 名称与徽章诊断','Review only · Name and badge diagnostics');
    el('.bp-tabs').setAttribute('aria-label',t('行星详情分页','Planet detail tabs'));
    el('.bp-tabs').innerHTML = tabs.map((tab,i) => '<button type="button" role="tab" data-badge-tab="'+i+'" aria-selected="'+(i === currentTab)+'">'+local(tab)+'</button>').join('');
    el('.bp-panel').style.setProperty('--bp-panel-width', widths[currentTab]);
    el('.bp-panel').classList.toggle('bp-tall', currentTab !== 0);
    el('.bp-type').innerHTML = local(s.type)+' <em>'+(s.moon ? t('卫星','Moon') : t('主行星','Primary'))+(selected === 0 ? t(' · 横躺自转',' · Horizontal rotation') : '')+'</em>';
    el('.bp-size').className = 'bp-size bp-tier-'+(s.mult >= 4 ? 'violet' : s.mult > 1 ? 'cyan' : 'neutral');
    el('.bp-size').textContent = s.mult+'×';
    el('.bp-size').setAttribute('aria-label',tooltip());
    el('.bp-tip strong').textContent = t('行星尺寸倍率','Planet size multiplier');
    el('.bp-tip span').textContent = tooltip();
    el('.bp-edit').setAttribute('aria-label',t('编辑行星名称','Edit planet name'));
    paintName();
    renderTab();
    if (!editing && (document.activeElement === el('.bp-size') || el('.bp-size').matches(':hover'))) showTip();
    else hideTip();
  }

  function paintName() {
    el('.bp-name').textContent = name();
    el('.bp-name').title = name()+' · '+t('点击重命名','Click to rename');
    el('.bp-name').setAttribute('aria-label',t('重命名','Rename')+' '+name());
    el('.bp-map-name').textContent = name();
    el('.bp-name').hidden = editing;
    el('.bp-size').hidden = editing;
    el('.bp-edit').hidden = !editing;
    telemetry();
  }

  function telemetry() {
    if (!scene) return;
    const title = el('.bp-name');
    const slot = el('.bp-name-slot');
    const unit = parseFloat(getComputedStyle(el('.bp-panel')).getPropertyValue('font-size')) / 14;
    const trim = !editing && title.scrollWidth > title.clientWidth + 1 ? Math.round((slot.clientWidth-title.clientWidth)/unit) : 0;
    el('#badge-offset').textContent = '('+(trim ? -trim : 0)+', 0)';
    el('#badge-visible').textContent = String(!editing);
    el('#badge-visible').classList.toggle('bp-inactive',editing);
    el('#badge-override').textContent = JSON.stringify(overrides[selected]);
    el('#badge-override').title = overrides[selected];
  }

  function onClick(event) {
    const tab = event.target.closest('[data-badge-tab]');
    if (tab) { currentTab = Number(tab.dataset.badgeTab); paint(); return; }
    if (event.target.closest('.bp-name')) {
      editing = true;
      hideTip();
      paintName();
      const input = el('.bp-edit');
      input.value = name();
      input.focus();
      input.select();
    }
    if (event.target.closest('.bp-size')) showTip();
  }

  function finishName(commit) {
    if (!editing) return;
    editing = false;
    if (commit) {
      const value = el('.bp-edit').value.trim();
      overrides[selected] = value === local(sample().name) ? '' : value;
    }
    paintName();
  }

  function showTip() {
    if (editing) return;
    const tip = el('.bp-tip'), dock = el('.bp-dock'), badge = el('.bp-size');
    const label = el('.bp-name');
    tip.querySelector('strong').textContent = label.scrollWidth > label.clientWidth + 1 ? name() : t('行星尺寸倍率','Planet size multiplier');
    tip.hidden = false;
    const scale = dock.getBoundingClientRect().width / dock.offsetWidth || 1;
    const shift = (dock.getBoundingClientRect().right-badge.getBoundingClientRect().right)/scale;
    const limit = (dock.getBoundingClientRect().right - scene.getBoundingClientRect().left) / scale - tip.offsetWidth - 6;
    tip.style.right = Math.max(6, Math.min(shift,limit))+'px';
  }
  function hideTip() { if (scene) el('.bp-tip').hidden = true; }

  function dataRow(label, symbol, value, emph = false) {
    return '<div class="bp-data-row'+(symbol ? '' : ' bp-wide-value')+'"><span>'+label+'</span>'+(symbol ? icon(symbol) : '')+'<b'+(emph ? ' class="bp-emphasis"' : '')+'>'+value+'</b></div>';
  }
  function renderTab() {
    const s = sample(), area = el('.bp-content');
    const orbit = (s.moon ? t('环绕 '+s.parent+' 号星','Around #'+s.parent)+'  ' : '')+s.orbit.toFixed(3)+' AU';
    const ocean = s.gas ? '—' : selected < 2 ? t('水','Water') : t('无','None');
    if (currentTab === 0) {
      area.innerHTML = '<div class="bp-reshead"><span>▤</span><span>'+t('剩余储量','Remaining reserves')+'</span></div>'+
        dataRow(t('海洋类型','Ocean type'),'drop',ocean)+
        dataRow(t('适建区域','Construction area'),'ground',s.build.toFixed(1)+'%')+
        dataRow(t('风能利用率','Wind energy ratio'),'wind',s.wind === null ? '—' : s.wind+'%',s.wind > 100)+
        dataRow(t('光能利用率','Solar energy ratio'),'light',s.solar+'%')+
        '<div class="bp-scan-note">'+t('更多信息需要宇宙探索等级 ','More data at Universe Exploration Lv. ')+(selected ? '3' : '1')+'</div><div class="bp-sep"></div>'+
        dataRow(t('轨道半径','Orbit radius'),null,orbit)+
        dataRow(t('公转周期','Orbital period'),'orbit',s.period.toLocaleString('en-US')+t(' 秒',' s'))+
        dataRow(t('自转周期','Rotation period'),'globe',s.spin+t(' 秒',' s'))+
        dataRow(t('轨道倾角','Orbit inclination'),'angle',s.angles[0])+
        dataRow(t('升交点经度','Ascending node'),'orbit',s.angles[1])+
        dataRow(t('地轴倾角','Axial tilt'),'globe',s.angles[2]);
    } else if (currentTab === 1) {
      area.innerHTML = '<h4>'+t('航路','Routes')+'</h4><div class="bp-route-line">'+icon('orbit')+'<i></i>'+icon('planet')+'</div>'+
        dataRow(t('目的天体','Destination'),'planet','#'+(selected+1))+
        dataRow(t('轨道半径','Orbit radius'),'orbit',orbit)+
        '<p>'+t('此观测目标暂无登记航路。','No routes are recorded for this observation target.')+'</p>';
    } else if (currentTab === 2) {
      area.innerHTML = '<h4>'+local(s.type)+'</h4><p>'+t('这是一颗'+local(s.type)+(s.moon?'卫星':'行星')+'，有效半径为 '+radius()+' m。','This '+local(s.type).toLowerCase()+' '+(s.moon?'moon':'planet')+' has an effective radius of '+radius()+' m.')+'</p>'+
        dataRow(t('天体类别','Body category'),'globe',category())+
        dataRow(t('尺寸倍率','Size multiplier'),'globe',s.mult+'×')+
        dataRow(t('轨道半径','Orbit radius'),'orbit',orbit);
    } else {
      area.innerHTML = '<label class="bp-memo-label" for="badge-memo">'+t('天体备忘录','Planet memo')+'</label><textarea id="badge-memo" rows="6"></textarea>';
      const memo = el('textarea');
      memo.placeholder = t('记录这个天体的观测笔记…','Record observations about this body…');
      memo.value = memos[selected];
      memo.addEventListener('input',() => { memos[selected] = memo.value; });
    }
  }

  function unmount() {
    if (scene && editing) finishName(true);
    if (observer) observer.disconnect();
    if (map) map.stop();
    if (host) host.replaceChildren();
    host = scene = observer = map = null;
    editing = false;
  }
  function setLanguage(locale) {
    if (scene && editing) finishName(true);
    language = locale;
    if (scene) paint();
  }

  // The spherical texture and mesh share a rotation axis. The map uses an
  // orthographic projection and renders only the visible hemisphere of the grid.
  const tau = 2 * Math.PI;
  function hash(x,y,z) {
    let n = Math.imul(x,73856093) ^ Math.imul(y,19349663) ^ Math.imul(z,83492791);
    n = Math.imul(n ^ (n >>> 13),1274126177);
    return ((n ^ (n >>> 16)) >>> 0)/4294967295;
  }
  function noise(x,y,z) {
    const a=Math.floor(x), b=Math.floor(y), c=Math.floor(z);
    const smooth = n => n*n*(3-2*n);
    const u=smooth(x-a), v=smooth(y-b), w=smooth(z-c);
    const mix = (l,r,f) => l+(r-l)*f;
    return mix(mix(mix(hash(a,b,c),hash(a+1,b,c),u),mix(hash(a,b+1,c),hash(a+1,b+1,c),u),v),
      mix(mix(hash(a,b,c+1),hash(a+1,b,c+1),u),mix(hash(a,b+1,c+1),hash(a+1,b+1,c+1),u),v),w);
  }
  function relief(x,y,z) {
    return .52*noise(x,y,z)+.27*noise(2*x,2*y,2*z)+.14*noise(4*x,4*y,4*z)+.07*noise(8*x,8*y,8*z);
  }
  const textures = new Map();
  function terrain(index) {
    if (textures.has(index)) return textures.get(index);
    const tw=512, th=256, pixels=new Uint8ClampedArray(tw*th*3), s=samples[index];
    for (let row=0; row<th; row++) {
      const lat = (row/th-.5)*Math.PI, cy = Math.cos(lat), y=Math.sin(lat);
      for (let col=0; col<tw; col++) {
        const lon = (col/tw-.5)*tau, x=cy*Math.sin(lon), z=cy*Math.cos(lon);
        const height = relief(x*3+12+index*4,y*3+9,z*3+4);
        const detail = noise(x*28+6,y*28+8,z*28+5);
        const land = height > .485;
        const coast = Math.max(0,1-Math.abs(height-.485)*100);
        const bands = .5+.5*Math.sin((y*20+height*.85)*Math.PI);
        const value = s.gas ? .33+.46*bands+.16*height : (land ? .25+height*.45 : .12+height*.27)+detail*.065+coast*.27;
        const offset = (row*tw+col)*3;
        for (let k=0; k<3; k++) pixels[offset+k] = s.color[k]*value+(s.gas ? 8 : land ? 14 : 2)+(k===2 && !land ? 7 : 0);
      }
    }
    const result = {pixels,tw,th};
    textures.set(index,result);
    return result;
  }

  function globeBitmap() {
    const size=384, r=size/2-1, off=document.createElement('canvas');
    off.width = off.height = size;
    const ctx=off.getContext('2d'), frame=ctx.createImageData(size,size), total=size*size;
    const longitude=new Int16Array(total), textureRow=new Uint16Array(total), light=new Float32Array(total), rim=new Float32Array(total);
    const tilt=.24, pole=.23;
    longitude.fill(-1);
    for (let i=0; i<total; i++) {
      const x=(i%size-r)/r, y=(Math.floor(i/size)-r)/r;
      const zz=1-x*x-y*y;
      if (zz<0) continue;
      const z=Math.sqrt(zz), a=x*Math.cos(tilt)+y*Math.sin(tilt), b=-x*Math.sin(tilt)+y*Math.cos(tilt);
      const lat=Math.asin(-b*Math.cos(pole)+z*Math.sin(pole)), depth=b*Math.sin(pole)+z*Math.cos(pole);
      longitude[i]=Math.floor((Math.atan2(a,depth)/tau+.5)*512);
      textureRow[i]=Math.min(255,Math.floor((lat/Math.PI+.5)*256));
      light[i]=.31+Math.max(0,-.50*x-.76*y+.48*z)*1.29;
      rim[i]=Math.pow(1-z,3.4)*(.35+.65*(1-y)*.5);
      frame.data[i*4+3]=Math.min(255,Math.sqrt(zz)*3200);
    }
    return function draw(surface,theta) {
      const shift=Math.floor(theta/tau*surface.tw);
      const output=frame.data, texture=surface.pixels;
      for (let i=0; i<total; i++) {
        if (longitude[i]<0) continue;
        const src=(textureRow[i]*surface.tw+((longitude[i]-shift)&511))*3, p=i*4, edge=rim[i], shade=light[i];
        output[p]=texture[src]*shade+edge*75;
        output[p+1]=texture[src+1]*shade+edge*200;
        output[p+2]=texture[src+2]*shade+edge*227;
      }
      ctx.putImageData(frame,0,0);
      return off;
    };
  }

  function mesh(ctx,cx,cy,r,theta) {
    const tilt=.24, pole=.23;
    const ct=Math.cos(tilt), st=Math.sin(tilt), cp=Math.cos(pole), sp=Math.sin(pole);
    function strokeLine(points, fixed, meridian, major) {
      ctx.beginPath();
      let pen=false;
      for (let k=0; k<=points; k++) {
        const lat = meridian ? (k/points-.5)*Math.PI : fixed;
        const lon = (meridian ? fixed : k/points*tau)+theta;
        const cl=Math.cos(lat), y=Math.sin(lat), x=cl*Math.sin(lon), z=cl*Math.cos(lon);
        const vertical = -y*cp+z*sp, depth=y*sp+z*cp;
        const dx=cx+r*(x*ct-vertical*st), dy=cy+r*(x*st+vertical*ct);
        if (depth >= -.004) {
          if (pen) ctx.lineTo(dx,dy); else ctx.moveTo(dx,dy);
          pen=true;
        } else pen=false;
      }
      ctx.strokeStyle = major ? 'rgba(137,236,232,.55)' : 'rgba(128,220,226,.37)';
      ctx.lineWidth = r*(major ? .0045 : .0028);
      ctx.stroke();
    }
    for (let lat=-75; lat<=75; lat+=15) strokeLine(120,lat*Math.PI/180,false,lat===0);
    for (let lon=0; lon<360; lon+=15) strokeLine(64,lon*Math.PI/180,true,lon%90===0);
  }

  function drawSky(w,h) {
    const canvas=document.createElement('canvas');
    canvas.width=w; canvas.height=h;
    const ctx=canvas.getContext('2d');
    const fog=document.createElement('canvas');
    fog.width=260; fog.height=Math.max(80,Math.round(fog.width*h/w));
    const fc=fog.getContext('2d'), clouds=fc.createImageData(fog.width,fog.height);
    for (let i=0; i<fog.width*fog.height; i++) {
      const x=(i%fog.width)/fog.width, y=Math.floor(i/fog.width)/fog.height;
      const v=relief(x*3.7+19,y*4.1+15,3);
      const band=Math.exp(-Math.pow((y-.75+x*.6+v*.28)/.24,2));
      const dust=Math.pow(v,2.3)*band;
      clouds.data.set([2+10*dust,9+15*v+65*dust,15+18*v+66*dust,255],i*4);
    }
    fc.putImageData(clouds,0,0); ctx.drawImage(fog,0,0,w,h);
    let seed=700191;
    function random() { seed = (Math.imul(seed,1664525)+1013904223)>>>0; return seed/4294967296; }
    const unit=h/800;
    for (let i=0; i<1450; i++) {
      const x=random()*w, y=random()*h, depth=random(), size=(.22+depth**5*1.2)*unit;
      ctx.globalAlpha=.15+depth**2*.58;
      ctx.fillStyle = i%11 ? '#bef8fa' : '#f2d4ab';
      ctx.beginPath(); ctx.arc(x,y,size,0,tau); ctx.fill();
      if (depth>.993) {
        const g=ctx.createRadialGradient(x,y,0,x,y,8*unit);
        g.addColorStop(0,'rgba(145,231,245,.6)'); g.addColorStop(1,'transparent');
        ctx.fillStyle=g; ctx.fillRect(x-8*unit,y-8*unit,16*unit,16*unit);
        ctx.fillStyle='#c4ebfc'; ctx.fillRect(x-4*unit,y-.32*unit,8*unit,.64*unit);
      }
    }
    ctx.globalAlpha=1;
    return canvas;
  }

  function createMap(canvas,index) {
    const ctx=canvas.getContext('2d'), bitmap=globeBitmap();
    let w=0,h=0,sky,frameId=0,last=0,active=true,angle=.42,surface=terrain(index);
    const quiet=window.matchMedia('(prefers-reduced-motion: reduce)');
    function orbit(cx,cy,r,start,end,opacity) {
      ctx.beginPath(); ctx.ellipse(cx,cy,r*1.76,r*.39,-.24,start,end);
      ctx.strokeStyle='rgba(123,216,222,'+opacity+')'; ctx.lineWidth=Math.max(.65,r*.004); ctx.stroke();
    }
    function render() {
      if (!w || !h) return;
      const cx=w*.455, cy=h*.465, r=Math.min(h*.254,w*.195);
      ctx.drawImage(sky,0,0);
      const aura=ctx.createRadialGradient(cx,cy,r*.57,cx,cy,r*1.7);
      aura.addColorStop(0,'rgba(32,178,184,.18)'); aura.addColorStop(.55,'rgba(24,146,163,.09)'); aura.addColorStop(1,'transparent');
      ctx.fillStyle=aura; ctx.fillRect(cx-r*1.7,cy-r*1.7,r*3.4,r*3.4);
      ctx.strokeStyle='rgba(135,203,213,.23)'; ctx.lineWidth=Math.max(.7,h*.0009);
      ctx.beginPath(); ctx.ellipse(w*.01,h*.71,w*.93,h*.39,.26,0,tau); ctx.stroke();
      ctx.strokeStyle='rgba(111,186,198,.12)';
      ctx.beginPath(); ctx.ellipse(w*.60,h*.85,w*.78,h*.22,-.25,0,tau); ctx.stroke();
      orbit(cx,cy,r,0,tau,.28);
      ctx.drawImage(bitmap(surface,angle),cx-r,cy-r,r*2,r*2);
      mesh(ctx,cx,cy,r,angle);
      ctx.beginPath(); ctx.arc(cx,cy,r*.998,0,tau);
      ctx.lineWidth=Math.max(.6,r*.0045); ctx.strokeStyle='rgba(114,234,238,.35)'; ctx.stroke();
      orbit(cx,cy,r,.11,Math.PI-.07,.62);
      const orbitalPhase=2.27+Math.sin(angle*.4)*.13;
      const ox=r*1.76*Math.cos(orbitalPhase), oy=r*.39*Math.sin(orbitalPhase);
      const sx=cx+ox*Math.cos(-.24)-oy*Math.sin(-.24), sy=cy+ox*Math.sin(-.24)+oy*Math.cos(-.24), sr=r*.075;
      const moon=ctx.createRadialGradient(sx-sr*.4,sy-sr*.55,0,sx,sy,sr);
      moon.addColorStop(0,'#a7c8d4'); moon.addColorStop(.55,'#607d8f'); moon.addColorStop(1,'#172e3a');
      ctx.fillStyle=moon;ctx.beginPath();ctx.arc(sx,sy,sr,0,tau);ctx.fill();
      mesh(ctx,sx,sy,sr,angle*1.8);
    }
    function resize() {
      if (!active || !canvas.clientWidth || !canvas.clientHeight) return;
      const ratio=Math.min(1.8,1800/canvas.clientWidth,1100/canvas.clientHeight,window.devicePixelRatio || 1);
      w=Math.max(1,Math.round(canvas.clientWidth*ratio));h=Math.max(1,Math.round(canvas.clientHeight*ratio));
      canvas.width=w;canvas.height=h;sky=drawSky(w,h);render();
    }
    function tick(time) {
      if (!active) return;
      if (!document.hidden && !quiet.matches && time-last>65) {
        angle=(angle+Math.min(time-last,160)*.000048)%tau;
        last=time;render();
      }
      frameId=requestAnimationFrame(tick);
    }
    const ro=new ResizeObserver(resize);
    ro.observe(canvas);
    resize();frameId=requestAnimationFrame(tick);
    return {setSample(i) {surface=terrain(i);render();},stop() {active=false;ro.disconnect();cancelAnimationFrame(frameId);}};
  }
  window.TitanBadge = {mount,setLanguage,unmount,context:()=>({sample:selected,tab:currentTab,editing})};
})();

/* Procedural projection of a star catalogue. The native destination screen sits behind the modal. */
function drawDestinationMap(canvas, width, height) {
  const resolution = Math.min(1, 1920 / width);
  canvas.width = Math.round(width * resolution);
  canvas.height = Math.round(height * resolution);
  const ctx = canvas.getContext('2d');
  const w = canvas.width, h = canvas.height;
  ctx.clearRect(0, 0, w, h);
  let seed = 78431;
  const rand = () => ((seed = (Math.imul(1664525, seed) + 1013904223) >>> 0) / 4294967296);
  function glow(x, y, radius, rgb, alpha) {
    const g = ctx.createRadialGradient(x, y, 0, x, y, radius);
    g.addColorStop(0, 'rgba(' + rgb + ',' + alpha + ')');
    g.addColorStop(.4, 'rgba(' + rgb + ',' + alpha * .36 + ')');
    g.addColorStop(1, 'rgba(' + rgb + ',0)');
    ctx.fillStyle = g; ctx.fillRect(x-radius,y-radius,radius*2,radius*2);
  }
  for (let i=0;i<140;i++) {
    const x=rand()*w, y=h*(.78-.68*x/w)+(rand()-.5)*h*.46;
    glow(x,y,(.02+rand()*.10)*w,i%4===0?'91,92,140':'49,100,128',.014+rand()*.045);
  }
  for(let i=0;i<1900;i++) {
    const x=rand()*w, y=rand()*h, r=Math.pow(rand(),4)*1.15+.23;
    ctx.fillStyle='rgba('+(i%7===0?'241,193,151':'154,198,223')+','+(.11+rand()*.62)+')';
    ctx.beginPath();ctx.arc(x,y,r,0,Math.PI*2);ctx.fill();
    if(r>1.32)glow(x,y,6,'119,198,235',.23);
  }
  const stars=Array.from({length:29},()=>({x:rand()*w,y:rand()*h}));
  ctx.lineWidth=.75;
  for(const s of stars) {
    const ns=stars.filter(o=>o!==s).sort((a,b)=>Math.hypot(a.x-s.x,a.y-s.y)-Math.hypot(b.x-s.x,b.y-s.y));
    for(const n of ns.slice(0,2)){
      ctx.strokeStyle='#4d849e29';ctx.beginPath();ctx.moveTo(s.x,s.y);ctx.lineTo(n.x,n.y);ctx.stroke();
    }
    glow(s.x,s.y,12,'119,196,223',.32);
    ctx.fillStyle='#b3d9e6a8';ctx.beginPath();ctx.arc(s.x,s.y,1.55,0,Math.PI*2);ctx.fill();
  }
  ctx.save();ctx.translate(w*.42,h*.61);ctx.rotate(-.27);
  for(let i=1;i<6;i++){ctx.beginPath();ctx.strokeStyle='rgba(97,148,174,'+(.1-i*.01)+')';ctx.ellipse(0,0,w*.107*i,h*.09*i,0,0,Math.PI*2);ctx.stroke()}
  ctx.restore();
}

/* The review record is local to this browser and origin. */
(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const icon = name => '<svg class="ico" aria-hidden="true"><use href="#i-' + name + '"/></svg>';
  const safe = value => String(value ?? '').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const sceneNames={setup:['新星系配置面板','Galaxy setup panel'],badge:['局内行星尺寸徽章','In-game planet size badge']};
  const modeNames={Simple:['简单','Simple'],Expert:['专家','Expert'],Master:['大师','Master'],Profiles:['用户配置','Profiles'],Badge:['行星详情','Planet detail']};
  const scenarioNames={
    '':['选择快速演示场景','Choose a scenario'],
    alternate:['简单 · 另一组实测种子','Simple · Alternate captured seed'],
    jump:['简单 · 大型世界与目标定位','Simple · Locate a large world'],
    expert:['专家 · 9 档柱状权重','Expert · Nine size weights'],
    master:['大师 · 四星 2+2 轨道图','Master · Quadruple 2+2 orbits'],
    profiles:['用户配置 · 草稿隔离浏览','Profiles · Browse with draft isolation'],
    invalid:['输入校验拦截演示','Validation · Block invalid input'],
    failure:['预览失败 · 原地重试','Preview failure · Retry'],
    loading:['预览计算中','Preview in progress'],
    rogue:['实验 · 流浪开局','Experimental · Rogue start'],
    json:['用户配置 · JSON 导入导出','Profiles · JSON transfer'],
    legacy:['旧配置迁移提示','Legacy configuration notice'],
    combat:['旧版多星配置 · 和平模式限制','Legacy multi-star profile · Peace-mode restriction'],
    dyson:['戴森半径不可用','Unavailable Dyson radius']
  };
  const checks=[
    ['split','左右分栏独立滚动，主要操作始终可见','Both panes scroll independently and primary actions stay visible'],
    ['simple','简单模式两次操作内看到预设效果','Reach a Simple preset result within two clicks'],
    ['jump','亮点一键定位，目标可见且不重新生成','Jump once to a visible target without regeneration'],
    ['expert','专家步进器与九档尺寸权重可编辑','Edit Expert steppers and both nine-tier weight grids'],
    ['master','大师多星层级与轨道图可交互','Inspect the Master hierarchy and interactive orbit chart'],
    ['profiles','浏览用户配置时保留当前草稿','Browse profiles while preserving the current draft'],
    ['protect','取消替换预设或切换演示场景后，自定义权重仍在','Cancel replacing an edited draft and check that its weights survive'],
    ['invalid','错误在输入框旁显示，更正后恢复预览和开局按钮','Correct an inline error and recover the preview and start action'],
    ['pending','预览等待或重试时，旧结果有状态提示，开局不可用','Check stale results and the disabled start action while waiting or retrying'],
    ['transfer','导入导出配置，并检查旧配置与和平模式提示','Check profile transfer, the legacy notice and the peace-mode restriction'],
    ['rogue','确认流浪开局的适用设置','Inspect the applicable settings for a rogue start'],
    ['small','1366×768 下可浏览星系详情、编辑权重并开始游戏','Inspect system details, edit weights and reach Start at 1366×768'],
    ['badge','三个徽章色档与上方悬停提示正确','Inspect all three badge tiers and the tooltip above the panel'],
    ['rename','重命名时使用完整宽度，名称不含尺寸后缀','Rename at full width and save a name free of badge text'],
    ['language','中英文换行、长名截断与各分辨率布局','Check bilingual wrapping, long-name truncation and layout at each resolution']
  ];
  const severityNames={blocker:['阻断','Blocker'],suggestion:['建议','Suggestion'],detail:['细节','Detail']};
  const statusNames={pending:['待测','Untested'],pass:['通过','Pass'],adjust:['需微调','Needs work']};
  const storageKey='titan-worlds.ui-review.v1';
  let lang='zh',scene='setup',selectedScenario='',viewport='fit',folded=false,drawerTab='notes',drawerOpen=false;
  let placing=false,pinsVisible=true,storageOK=true,feedbackTimer,previousFocus=null,fitSize=[1280,800],mountedBadge=false;
  let draftText='',draftSeverity='suggestion',pending=null;
  let record={schemaVersion:1,nextNumber:1,notes:[],checklist:{}};
  try {
    const raw=JSON.parse(localStorage.getItem(storageKey)||'null');
    if(raw?.schemaVersion===1 && Array.isArray(raw.notes) && raw.checklist && typeof raw.checklist==='object') {
      record=raw;
      record.nextNumber=Math.max(1,...record.notes.map(n=>Number(n.number)+1||1),Number(raw.nextNumber)||1);
    }
    lang=localStorage.getItem(storageKey+'.lang')==='en'?'en':'zh';
  } catch {storageOK=false}
  const tr=(zh,en)=>lang==='zh'?zh:en;
  const pair=(arr)=>tr(...arr);
  const text=(id,value)=>{$(id).textContent=value};
  const buttonText=(id,value)=>{$(id).querySelector('span').textContent=value};
  const options=(dict,selected)=>Object.entries(dict).map(([k,v])=>'<option value="'+safe(k)+'"'+(k===selected?' selected':'')+'>'+safe(pair(v))+'</option>').join('');
  const viewportNames=()=>({fit:['自适应','Adaptive fit'],'1280x800':['1280 × 800','1280 × 800'],'1366x768':['1366 × 768','1366 × 768'],'1920x1080':['1920 × 1080','1920 × 1080'],'2560x1440':['2560 × 1440','2560 × 1440'],'3840x2160':['3840 × 2160 · 4K','3840 × 2160 · 4K']});
  function persist(exported=false) {
    record.needsExport=!exported;
    try{localStorage.setItem(storageKey,JSON.stringify(record));storageOK=true}catch{storageOK=false}
    refreshFooter();
  }
  function tell(message){clearTimeout(feedbackTimer);text('toast',message);$('toast').hidden=false;feedbackTimer=setTimeout(()=>$('toast').hidden=true,2700)}
  function context() {
    const detail=scene==='setup'?window.TWSetup.context():window.TitanBadge.context();
    return {scene,mode:scene==='setup'?detail.mode:'Badge',language:lang,viewport,width:fitSize[0],height:fitSize[1],...Object.fromEntries(Object.entries(detail).filter(([k])=>!['language','scene','mode','viewport','width','height'].includes(k)))};
  }
  function tags(c) {
    const vp=(c.viewport==='fit'?tr('自适应','Fit')+' · ':'')+(c.width||'?')+'×'+(c.height||'?');
    return [pair(sceneNames[c.scene]||sceneNames.setup),pair(modeNames[c.mode]||modeNames.Badge),c.language==='zh'?'中文':'English',vp];
  }
  function refreshFooter() {
    text('storage-status',!storageOK?tr('当前会话 · 请导出评审记录','Session only · Export to keep your review'):
      (record.needsExport ?? (record.notes.length>0 || Object.keys(record.checklist).length>0))
        ?tr('本地有尚未导出的评审更改','Local review changes await export')
        :tr('评审记录保存在此浏览器','Reviews saved in this browser'));
    buttonText('hide-pins',pinsVisible?tr('隐藏标点','Hide pins'):tr('显示标点','Show pins'));
    buttonText('pin-stage',placing?tr('取消标点','Cancel pin'):tr('在画面标点','Pin on stage'));
    $('hide-pins').setAttribute('aria-pressed',String(pinsVisible));
    $('pin-stage').setAttribute('aria-pressed',String(placing));
    text('note-count',record.notes.length);
  }
  function updateChrome() {
    document.documentElement.lang=lang==='zh'?'zh-CN':'en';
    document.title='Titan Worlds · '+tr('界面评审','UI Review');
    text('workspace-title',tr('界面评审工作台','UI Review Workbench'));
    buttonText('notes-open',tr('评审批注 & 导出','Review notes & export'));
    $('notes-open').setAttribute('aria-label',tr('评审批注与导出','Review notes and export'));
    text('scene-label',tr('场景','SCENE'));text('scenario-label',tr('快速演示场景','QUICK SCENARIOS'));text('viewport-label',tr('模拟视口','VIEWPORT'));
    $('scene').innerHTML=options(sceneNames,scene);$('scenario').innerHTML=options(scenarioNames,scene==='setup'?selectedScenario:'');$('viewport').innerHTML=options(viewportNames(),viewport);
    text('scene-title',pair(sceneNames[scene]));text('map-title',tr('设置目的地','Set Destination'));text('map-cta',tr('开始游戏','Start game'));
    $('toolbar').setAttribute('aria-label',tr('评审辅助栏','Review Bar'));
    for(const l of ['zh','en'])$(l).setAttribute('aria-pressed',String(l===lang));
    const foldLabel=folded?tr('展开评审工具','Expand review tools'):tr('收起评审工具','Collapse review tools');
    buttonText('fold',foldLabel);$('fold').setAttribute('aria-label',foldLabel);$('fold').setAttribute('aria-expanded',String(!folded));$('toolbar').hidden=folded;
    refreshFooter();resizeStage();
  }
  function resizeStage() {
    const aw=$('aperture').clientWidth,ah=$('aperture').clientHeight;
    if(!aw||!ah)return;
    // Fit has the browser's aspect ratio on desktop and a complete 1280 × 800 stage on narrow displays.
    const fitScale=Math.min(1,aw/1280,ah/800);
    let [width,height]=viewport==='fit'?(aw/ah<1.25?[1280,800]:[Math.round(aw/fitScale),Math.round(ah/fitScale)]):viewport.split('x').map(Number);
    const scale=Math.min(aw/width,ah/height);
    const frame=$('frame');
    frame.style.width=width+'px';frame.style.height=height+'px';
    frame.style.transform='translate(-50%,-50%) scale('+scale+')';
    frame.style.setProperty('--pin-scale',1/scale);
    if(fitSize[0]!==width||fitSize[1]!==height||!$('map').dataset.drawn){drawDestinationMap($('map'),width,height);$('map').dataset.drawn='true'}
    fitSize=[width,height];text('dimension',width+' × '+height);text('scale',tr('缩放预览 ','Preview scale ')+Math.round(scale*100)+'%');
  }
  function switchScene(next) {
    if(next!==scene){
      placing=false;pending=null;scene=next;
      $('setup-host').hidden=scene!=='setup';$('badge-host').hidden=scene!=='badge';
      if(scene==='badge'){window.TitanBadge.mount($('badge-host'),lang);mountedBadge=true}
      else if(mountedBadge){window.TitanBadge.unmount();mountedBadge=false;window.TWSetup.redraw()}
    }
    updateChrome();renderPins();
  }
  function changeLanguage(next){
    if(next===lang)return;
    lang=next;try{localStorage.setItem(storageKey+'.lang',lang)}catch{storageOK=false}
    window.TWSetup.setLanguage(lang);if(mountedBadge)window.TitanBadge.setLanguage(lang);
    updateChrome();renderPins();if(drawerOpen)renderDrawer();
  }
  function relevant(pin,now) {
    if(pin.scene!==now.scene||pin.mode!==now.mode)return false;
    const fields=pin.scene==='setup'?['seed','preset','view','systemId','targetId']:['sample','tab'];
    return fields.every(k=>pin[k]==null||now[k]==null||pin[k]===now[k]);
  }
  function renderPins() {
    const layer=$('pins');layer.classList.toggle('placing',placing);
    const now=context();
    const visible=pinsVisible?record.notes.filter(n=>n.pin&&!n.resolved&&relevant(n.context,now)):[];
    layer.innerHTML=visible.map(n=>'<button class="stage-pin '+(n.severity==='blocker'?'important':'')+'" data-note="'+Number(n.number)+'" style="left:'+Number(n.pin.x)+'%;top:'+Number(n.pin.y)+'%" title="'+safe(n.text)+'" aria-label="'+safe(tr('批注','Note')+' '+n.number)+'">'+Number(n.number)+'</button>').join('');
  }
  function beginPin(){
    if(placing){placing=false;renderPins();refreshFooter();return}
    if(drawerOpen)closeDrawer();
    pending=null;placing=true;renderPins();refreshFooter();
    tell(tr('点击画面放置标点，Esc 取消','Click the stage to place a pin. Esc cancels.'));
  }
  function finishPin(x,y){
    pending={pin:{x:+Math.max(0,Math.min(100,x)).toFixed(3),y:+Math.max(0,Math.min(100,y)).toFixed(3)},context:context()};
    placing=false;renderPins();refreshFooter();openDrawer('notes');$('comment').focus();
  }
  function openDrawer(tab='notes',selected=null){
    if(!drawerOpen)previousFocus=document.activeElement;
    drawerTab=tab;drawerOpen=true;placing=false;
    $('drawer-scrim').hidden=false;$('drawer').hidden=false;document.querySelector('.workbench').inert=true;
    renderDrawer();if(selected)$('entry-'+selected)?.scrollIntoView({block:'center'});
    $('drawer-close').focus();
  }
  function closeDrawer(){
    drawerOpen=false;$('drawer-scrim').hidden=true;$('drawer').hidden=true;document.querySelector('.workbench').inert=false;
    (previousFocus?.isConnected?previousFocus:$('notes-open')).focus({preventScroll:true});
  }
  function noteHtml(n){
    const sev=severityNames[n.severity]||severityNames.suggestion;
    const coords=n.pin?' · ('+n.pin.x+'%, '+n.pin.y+'%)':'';
    return '<article class="note-entry '+(n.resolved?'resolved':'')+'" id="entry-'+Number(n.number)+'"><div class="note-heading"><b class="sequence">#'+Number(n.number)+'</b><b class="severity '+safe(n.severity)+'">'+pair(sev)+'</b>'+(n.resolved?'<span class="note-tag">'+tr('已解决','Resolved')+'</span>':'')+'</div><p>'+safe(n.text)+'</p><div class="note-meta">'+safe(tags(n.context).join(' · ')+coords)+'</div><div class="note-actions"><button data-resolve="'+Number(n.number)+'">'+(n.resolved?tr('重新打开','Reopen'):tr('标为已解决','Resolve'))+'</button><button data-delete="'+Number(n.number)+'">'+tr('删除','Delete')+'</button></div></article>';
  }
  function checklistHtml(){
    const done=checks.filter(([id])=>record.checklist[id]?.status==='pass').length;
    return '<div class="note-meta">'+tr('已通过 ','Passed ')+done+' / '+checks.length+'</div><div class="check-summary"><i style="width:'+done/checks.length*100+'%"></i></div>'+checks.map(([id,zh,en])=>{
      const entry=record.checklist[id]||{};return '<section class="check-entry"><strong>'+tr(zh,en)+'</strong><div class="check-status">'+Object.entries(statusNames).map(([s,n])=>'<button data-check="'+id+'" data-value="'+s+'" aria-pressed="'+((entry.status||'pending')===s)+'">'+pair(n)+'</button>').join('')+'</div><input data-check-note="'+id+'" aria-label="'+safe(tr(zh,en)+' · '+tr('备注','Note'))+'" placeholder="'+tr('添加备注…','Add a checklist note…')+'" value="'+safe(entry.note)+'"></section>';
    }).join('');
  }
  function renderDrawer() {
    const current=pending?.context||context();
    const notes='<div class="context-tags">'+tags(current).map(t=>'<span>'+safe(t)+'</span>').join('')+'</div><label for="comment">'+tr('添加评审批注','Add a review note')+'</label><textarea id="comment" maxlength="6000" placeholder="'+tr('记录观察到的行为或需要调整的细节…','Describe what you observed or would change…')+'">'+safe(draftText)+'</textarea><div class="compose-row"><div><label for="severity">'+tr('级别 ','Severity ')+'</label><select id="severity">'+options(severityNames,draftSeverity)+'</select></div><button class="review-pin" id="composer-pin">'+icon('pin')+(pending?'('+pending.pin.x+'%, '+pending.pin.y+'%)':tr('在画面标点','Pin on stage'))+'</button><button class="action-primary" id="add-note" '+(draftText.trim()?'':'disabled')+'>'+tr('添加批注','Add note')+'</button></div><div class="note-list">'+(record.notes.length?record.notes.slice().reverse().map(noteHtml).join(''):'<p class="empty-list">'+tr('暂无批注','No review notes yet.')+'</p>')+'</div>';
    $('drawer').innerHTML='<div class="drawer-head">'+icon('note')+'<h2 id="drawer-title">'+tr('评审批注 & 导出','Review notes & export')+'</h2><button class="drawer-close" id="drawer-close" aria-label="'+tr('关闭','Close')+'">'+icon('close')+'</button></div><div class="drawer-tabs" role="tablist"><button role="tab" aria-selected="'+(drawerTab==='notes')+'" data-drawer-tab="notes">'+tr('批注','Notes')+' · '+record.notes.length+'</button><button role="tab" aria-selected="'+(drawerTab==='checks')+'" data-drawer-tab="checks">'+tr('验收清单','Acceptance checklist')+'</button></div><div class="drawer-content" role="tabpanel">'+(drawerTab==='notes'?notes:checklistHtml())+'</div><div class="drawer-actions"><button id="copy-md">'+icon('copy')+tr('复制 Markdown','Copy Markdown')+'</button><button data-download="md">'+icon('save')+'.md</button><button data-download="json">'+icon('save')+'.json</button></div>';
  }
  function report(){
    return {schemaVersion:1,exportedAt:new Date().toISOString(),project:'Titan Worlds',language:lang,
      checklist:checks.map(([id,zh,en])=>({id,label:tr(zh,en),status:record.checklist[id]?.status||'pending',note:record.checklist[id]?.note||''})),
      annotations:record.notes.map(n=>({...n,contextTags:tags(n.context)}))};
  }
  function markdown(data){
    const lines=['# Titan Worlds · '+tr('界面评审','UI Review'),'',data.exportedAt,'','## '+tr('验收清单','Acceptance checklist'),''];
    for(const item of data.checklist)lines.push('- ['+(item.status==='pass'?'x':' ')+'] '+item.label+' — '+pair(statusNames[item.status]||statusNames.pending)+(item.note?' · '+item.note:''));
    lines.push('','## '+tr('评审批注','Annotations'),'');
    for(const n of data.annotations){
      lines.push('### #'+n.number+' · '+pair(severityNames[n.severity])+(n.resolved?' · '+tr('已解决','Resolved'):''),'','['+n.contextTags.join(' · ')+']');
      const details=Object.entries(n.context).filter(([k])=>!['scene','mode','language','viewport','width','height'].includes(k));
      if(details.length)lines.push(details.map(([k,v])=>k+'='+String(v)).join(' · '));
      if(n.pin)lines.push(tr('标点 ','Pin ')+'('+n.pin.x+'%, '+n.pin.y+'%)');
      lines.push('',...n.text.split(/\r?\n/).map(line=>'> '+line),'');
    }
    return lines.join('\n')+'\n';
  }
  async function copyReport(){
    const content=markdown(report()),revision=JSON.stringify(record);
    try{
      if(!navigator.clipboard?.writeText)throw new Error('fallback');
      await navigator.clipboard.writeText(content);
    }catch{
      const box=document.createElement('textarea');box.value=content;box.style.cssText='position:fixed;left:-10000px';$('drawer').append(box);box.select();
      const ok=document.execCommand('copy');box.remove();
      if(!ok){tell(tr('浏览器未允许复制，可下载 .md','Clipboard unavailable. Download the .md file.'));return}
    }
    if (JSON.stringify(record)===revision) persist(true);
    tell(tr('Markdown 摘要已复制','Markdown summary copied'));
  }
  function download(ext){
    const data=report(),body=ext==='md'?markdown(data):JSON.stringify(data,null,2);
    const url=URL.createObjectURL(new Blob([body],{type:ext==='md'?'text/markdown;charset=utf-8':'application/json'}));
    const a=document.createElement('a');a.href=url;a.download='titan-worlds-review-'+data.exportedAt.slice(0,10)+'.'+ext;
    document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),1500);persist(true);tell(tr('已导出 ','Exported ')+'.'+ext);
  }
  $('drawer').addEventListener('input',e=>{
    const t=e.target;
    if(t.id==='comment'){draftText=t.value;$('add-note').disabled=!draftText.trim()}
    if(t.id==='severity')draftSeverity=t.value;
    if(t.dataset.checkNote){(record.checklist[t.dataset.checkNote]??={status:'pending'}).note=t.value;persist()}
  });
  $('drawer').addEventListener('click',e=>{
    const b=e.target.closest('button');if(!b)return;const d=b.dataset;
    if(b.id==='drawer-close'){closeDrawer();return}
    if(d.drawerTab){drawerTab=d.drawerTab;renderDrawer();return}
    if(b.id==='composer-pin'){beginPin();return}
    if(b.id==='copy-md'){void copyReport();return}
    if(d.download){download(d.download);return}
    if(b.id==='add-note'){
      if(!draftText.trim())return;
      record.notes.push({number:record.nextNumber++,createdAt:new Date().toISOString(),context:pending?.context||context(),pin:pending?.pin||null,severity:draftSeverity,text:draftText.trim(),resolved:false});
      draftText='';pending=null;persist();renderDrawer();renderPins();tell(tr('已保存评审批注','Review note saved'));return;
    }
    if(d.check){
      const scroll=$('drawer').querySelector('.drawer-content').scrollTop;
      (record.checklist[d.check]??={note:''}).status=d.value;
      persist();renderDrawer();$('drawer').querySelector('.drawer-content').scrollTop=scroll;
      $('drawer').querySelector('[data-check="'+d.check+'"][data-value="'+d.value+'"]').focus({preventScroll:true});return;
    }
    if(d.resolve||d.delete){
      const number=Number(d.resolve||d.delete),note=record.notes.find(n=>n.number===number);if(!note)return;
      if(d.resolve)note.resolved=!note.resolved;else record.notes=record.notes.filter(n=>n.number!==number);
      persist();renderDrawer();renderPins();
    }
  });
  $('pins').addEventListener('click',e=>{
    if(placing){const r=$('frame').getBoundingClientRect();finishPin((e.clientX-r.left)*100/r.width,(e.clientY-r.top)*100/r.height);return}
    const p=e.target.closest('[data-note]');if(p)openDrawer('notes',Number(p.dataset.note));
  });
  $('notes-open').onclick=()=>openDrawer();$('drawer-scrim').onclick=closeDrawer;
  $('pin-stage').onclick=beginPin;$('hide-pins').onclick=()=>{pinsVisible=!pinsVisible;refreshFooter();renderPins()};
  $('scene').onchange=e=>switchScene(e.target.value);
  $('scenario').onchange=e=>{const name=e.target.value;switchScene('setup');if(name)window.TWSetup.scenario(name);renderPins()};
  $('viewport').onchange=e=>{viewport=e.target.value;resizeStage();renderPins()};
  $('fold').onclick=()=>{folded=!folded;updateChrome()};
  $('zh').onclick=()=>changeLanguage('zh');$('en').onclick=()=>changeLanguage('en');
  document.addEventListener('keydown',e=>{
    if(e.key==='Escape'){if(drawerOpen)closeDrawer();else if(placing){placing=false;refreshFooter();renderPins()}}
    if(placing&&e.key==='Enter'){e.preventDefault();finishPin(50,50);return}
    if(drawerOpen && e.key==='Tab'){
      const focusable=[...$('drawer').querySelectorAll('button:not(:disabled),select,input,textarea')],first=focusable[0],last=focusable.at(-1);
      if(e.shiftKey&&document.activeElement===first){e.preventDefault();last.focus()}
      if(!e.shiftKey&&document.activeElement===last){e.preventDefault();first.focus()}
    }
  });
  window.TWSetup.mount($('setup-host'),{lang,onContext:()=>queueMicrotask(renderPins),onToast:tell,
    onScenario:id=>{selectedScenario=id;$('scenario').value=id}});
  // The detail scene owns its controls. Refresh the pin layer after a target or tab changes.
  $('badge-host').addEventListener('change',()=>queueMicrotask(renderPins));$('badge-host').addEventListener('click',()=>queueMicrotask(renderPins));
  new ResizeObserver(resizeStage).observe($('aperture'));
  updateChrome();renderPins();
})();
