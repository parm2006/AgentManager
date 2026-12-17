function normalize(questions){
 if(!Array.isArray(questions))return [];
 return questions.map(q=>{
   if(typeof q==='string')q={question:q};
   const text=String(q?.question||q?.text||q?.prompt||'');
   const opts=Array.isArray(q?.options)?q.options:[];
   const choices=opts.map((v,i)=>{
     const o=typeof v==='string'?{label:v}:v;
     const label=String(o?.label||o?.text||o?.value||'');
     return {label,description:String(o?.description||''),recommended:o?.recommended===true||o?.isRecommended===true||q.recommended===label||q.recommendedIndex===i||/\(recommended\)/i.test(label)};
   }).filter(c=>c.label);
   return {text,choices,multi:!!(q?.multiSelect||q?.multi_select||q?.multiple||q?.type==='multi_select'),custom:!choices.length||!!(q?.allowOther||q?.isOther||q?.allowFreeform)};
 }).filter(q=>q.text);
}
module.exports=normalize;
