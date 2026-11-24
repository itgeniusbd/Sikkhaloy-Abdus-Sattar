import fs from 'node:fs';import path from 'node:path';import {fileURLToPath} from 'node:url';
const root=path.resolve(path.dirname(fileURLToPath(import.meta.url)),'..'),out=path.resolve(process.env.BAITUSSALAM_BUILD_DIR||process.env.NAYATOLA_BUILD_DIR||process.env.ALFOUAD_BUILD_DIR||path.join(root,'dist'));
const skip=n=>/^\.env|^config(?:\.example|\.local)?\.json$|^config\.local\.php$|^install\.lock$|^appsettings.*\.json$|^web\.config$|\.(log|sql|db)$/i.test(n);
function cp(a,b){fs.mkdirSync(b,{recursive:true});for(const e of fs.readdirSync(a,{withFileTypes:true})){if(skip(e.name))continue;const p=path.join(a,e.name),q=path.join(b,e.name);if(e.isDirectory())cp(p,q);else fs.copyFileSync(p,q)}}
for(const folder of ['api','install'])cp(path.join(root,folder),path.join(out,folder));
for(const folder of ['','projects','hero','gallery','posts','pages','home-intro','identity','gallery'])fs.mkdirSync(path.join(out,'uploads',folder),{recursive:true});
fs.copyFileSync(path.join(root,'scripts','uploads.htaccess'),path.join(out,'uploads','.htaccess'));
for(const name of ['index.php'])fs.copyFileSync(path.join(root,name),path.join(out,name));
const pub=path.join(root,'public');
for(const name of ['.htaccess','institution-mark.svg','institution-mark.png','favicon-32.png','favicon-192.png','apple-touch-icon.png']){
  const src=path.join(pub,name); if(fs.existsSync(src)) fs.copyFileSync(src,path.join(out,name));
}
if(fs.existsSync(path.join(pub,'brand'))) cp(path.join(pub,'brand'),path.join(out,'brand'));
console.log('Baitussalam PHP hosting root copied without private config/uploads secrets');
