from PIL import Image, ImageDraw, ImageFilter, ImageFont, ImageChops
import numpy as np
from collections import deque
SRC='/home/box/agent-data/agents/5a704699-f6cd-4b03-bdbf-b9a00a55e0d3/attachments/d811de34609e6e2c1b7218b0ae2a6974f35398691ac57fb2559d963729c6ae73.png'
im=Image.open(SRC).convert('RGB')
a=np.asarray(im).astype(int)
h,w,_=a.shape
near=(a.min(axis=2)>=238)
# flood fill outer near-white from border
bg=np.zeros((h,w),bool); q=deque()
for x in range(w):
    for y in (0,h-1):
        if near[y,x] and not bg[y,x]: bg[y,x]=True; q.append((y,x))
for y in range(h):
    for x in (0,w-1):
        if near[y,x] and not bg[y,x]: bg[y,x]=True; q.append((y,x))
while q:
    y,x=q.popleft()
    for dy,dx in ((1,0),(-1,0),(0,1),(0,-1)):
        ny,nx=y+dy,x+dx
        if 0<=ny<h and 0<=nx<w and near[ny,nx] and not bg[ny,nx]:
            bg[ny,nx]=True; q.append((ny,nx))
alpha=np.where(bg,0,255).astype(np.uint8)
# soften edge: alpha by whiteness for pixels adjacent to bg
am=Image.fromarray(alpha).filter(ImageFilter.GaussianBlur(0.8))
rgba=im.copy(); rgba.putalpha(am)
bbox=Image.fromarray(alpha).getbbox(); print('bbox',bbox)
logo=rgba.crop(bbox)
logo.save('out/logo-transparent.png')
lw,lh=logo.size
def place(canvas_size, frac, bgcol=None):
    S=canvas_size
    c=Image.new('RGBA',(S,S),bgcol or (0,0,0,0))
    scale=frac*S/max(lw,lh)
    l=logo.resize((round(lw*scale),round(lh*scale)),Image.LANCZOS)
    c.alpha_composite(l,((S-l.width)//2,(S-l.height)//2))
    return c
# adaptive foreground: safe zone circle = 66/108 of size; logo diagonal-ish (round) -> fit max side at 0.60
place(1024,0.55).save('out/appicon.png')
place(1024,0.80).save('out/splash.png')
place(512,0.86,(255,255,255,255)).convert('RGB').save('out/icon_512.png')
# preview of round mask crop for check
p=place(432,0.60,(255,255,255,255)); m=Image.new('L',(432,432),0); ImageDraw.Draw(m).ellipse((0,0,431,431),fill=255)
pv=Image.new('RGBA',(432,432),(200,200,200,255)); pv.paste(p,(0,0),m); pv.save('out/preview_round.png')
# feature graphic 1024x500
W,H=1024,500
fg=Image.new('RGB',(W,H))
top=np.array([0x0B,0x3D,0x91]); bot=np.array([0x1E,0x88,0xE5])
g=np.zeros((H,W,3))
for x in range(W):
    t=x/(W-1); g[:,x,:]=top*(1-t)+bot*t
fg=Image.fromarray(g.astype(np.uint8)).convert('RGBA')
d=ImageDraw.Draw(fg)
# decorative circles
ov=Image.new('RGBA',(W,H),(0,0,0,0)); od=ImageDraw.Draw(ov)
od.ellipse((780,-160,1180,240),fill=(255,255,255,22)); od.ellipse((-120,330,240,690),fill=(255,255,255,18))
fg.alpha_composite(ov)
# white circle with logo
cx,cy,r=230,250,190
sh=Image.new('RGBA',(W,H),(0,0,0,0)); ImageDraw.Draw(sh).ellipse((cx-r+6,cy-r+10,cx+r+6,cy+r+10),fill=(0,0,0,90)); sh=sh.filter(ImageFilter.GaussianBlur(10)); fg.alpha_composite(sh)
d=ImageDraw.Draw(fg); d.ellipse((cx-r,cy-r,cx+r,cy+r),fill=(255,255,255,255))
scale=(2*r*0.86)/max(lw,lh); l=logo.resize((round(lw*scale),round(lh*scale)),Image.LANCZOS)
fg.alpha_composite(l,(cx-l.width//2,cy-l.height//2))
BN='/home/box/.fonts/bn/HindSiliguri-Bold.ttf'; BNM='/home/box/.fonts/bn/HindSiliguri-Medium.ttf'
EN='/usr/share/fonts/truetype/sand-box/google/Noto Sans/NotoSans-VariableFont_wdth,wght.ttf'
def font(p,s):
    f=ImageFont.truetype(p,s,layout_engine=ImageFont.Layout.RAQM)
    return f
x0=460
def fit(text,path,size,maxw):
    while True:
        f=font(path,size)
        if d.textlength(text,font=f)<=maxw or size<16: return f
        size-=2
lines=[('মুহাম্মাদিয়া শামসুল উলূম',BN,54,(255,255,255)),('ক্যাডেট মাদ্রাসা',BN,54,(255,255,255))]
y=120
for t,p,s,c in lines:
    f=fit(t,p,s,530); d.text((x0,y),t,font=f,fill=c); y+=f.size+14
fe=font(EN,26)
try: fe.set_variation_by_name('SemiBold')
except Exception as e: print(e)
d.text((x0,y+4),'Muhammadiya Shamsul Uloom Cadet Madrasha',font=fit('Muhammadiya Shamsul Uloom Cadet Madrasha',EN,26,540),fill=(220,235,255)); y+=50
# orange accent bar
d.rounded_rectangle((x0,y+8,x0+90,y+14),3,fill=(0xF5,0x9E,0x0B))
y+=34
f2=font(BNM,28); d.text((x0,y),'ফলাফল · হাজিরা · ফি · রুটিন · নোটিশ',font=f2,fill=(255,255,255)); y+=48
f3=font(BNM,22); d.text((x0,y),'কাঠি, গোপালগঞ্জ  •  Powered by Sikkhaloy',font=f3,fill=(200,220,255))
fg.convert('RGB').save('out/feature_1024x500.png')
