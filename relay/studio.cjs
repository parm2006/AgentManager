const http=require('http'),fs=require('fs'),path=require('path');
const base='http://127.0.0.1:43771', config=path.join(__dirname,'style.ini');
const bounds={slim:[100,240],cap:[18,40],wide:[380,680],row:[54,86],radius:[0,30],size:[12,17],font:[0,2],speed:[80,500],delay:[100,1000],reach:[0,50],timeout:[2,30],limit:[1,10],count:[0,1],sound:[0,1]};
const server=http.createServer(async(req,res)=>{
 res.setHeader('Cache-Control','no-store');
 res.setHeader('Content-Security-Policy',"default-src 'self'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; frame-ancestors 'none'; object-src 'none'");
 const send=(status,body,type='application/json')=>{res.writeHead(status,{'Content-Type':type+'; charset=utf-8'});res.end(body)};
 if('http://'+req.headers.host!==base)return send(403,'{}');
 try{
 if(req.method==='GET'&&req.url==='/')return send(200,fs.readFileSync(path.join(__dirname,'studio.html')),'text/html');
 if(req.url!=='/style')return send(404,'{}');
 if(req.method==='GET'){
 const settings={};
 if(fs.existsSync(config))for(const line of fs.readFileSync(config,'utf8').split('\n')){
 const [k,v]=line.split('=');if(Object.hasOwn(bounds,k))settings[k]=Number(v);
 }
 return send(200,JSON.stringify(settings));
 }
 if(req.method!=='POST'||req.headers.origin!==base||req.headers['content-type']!=='application/json')return send(403,'{}');
 let body='';for await(const chunk of req){body+=chunk;if(body.length>2048)return send(413,'{}')}
 const vals=JSON.parse(body),lines=[];
 for(const [k,[min,max]] of Object.entries(bounds)){
 if(!Number.isInteger(vals[k])||vals[k]<min||vals[k]>max)return send(400,'{}');
 lines.push(k+'='+vals[k]);
 }
 const tmp=config+'.'+process.pid+'.tmp';fs.writeFileSync(tmp,lines.join('\n'));fs.renameSync(tmp,config);
 send(200,'{"saved":true}');
 }catch{send(500,'{}')}
});
server.on('error',err=>{console.error(err.message);process.exitCode=1});
server.listen(43771,'127.0.0.1',()=>console.log('Relay Studio  '+base));
