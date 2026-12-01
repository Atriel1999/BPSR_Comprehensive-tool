from PIL import Image, ImageDraw, ImageFont, ImageFilter
import math
BOLD='/usr/share/fonts/opentype/noto/NotoSansCJK-Bold.ttc'; REG='/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc'
def kr(p,s):
    for i in range(10):
        f=ImageFont.truetype(p,s,index=i)
        if 'KR' in f.getname()[0]: return f
def grad(w,h,c1,c2,diag=True):
    im=Image.new('RGBA',(w,h))
    px=im.load()
    for y in range(h):
        for x in range(w):
            t=((x/w)*0.7+(y/h)*0.3) if diag else x/w
            px[x,y]=tuple(int(c1[i]+(c2[i]-c1[i])*t) for i in range(3))+(255,)
    return im
def rounded(im,r):
    m=Image.new('L',im.size,0); ImageDraw.Draw(m).rounded_rectangle([0,0,im.width-1,im.height-1],r,fill=255)
    im.putalpha(m); return im
S=4; N=128*S
def tile(c1,c2,glyph,name):
    im=grad(N,N,c1,c2); im=rounded(im,28*S)
    g=Image.new('RGBA',(N,N),(0,0,0,0)); d=ImageDraw.Draw(g); glyph(d)
    im.alpha_composite(g); im.resize((128,128),Image.LANCZOS).save(name)
W=(255,255,255,255); LW=14
def crosshair(d):
    c=N//2; r=140
    d.ellipse([c-r,c-r,c+r,c+r],outline=W,width=36)
    for a,b in [((c,c-r-70),(c,c-r+60)),((c,c+r-60),(c,c+r+70)),((c-r-70,c),(c-r+60,c)),((c+r-60,c),(c+r+70,c))]: d.line([a,b],fill=W,width=36)
    d.ellipse([c-30,c-30,c+30,c+30],fill=W)
def pin(d):
    c=N//2
    d.ellipse([c-120,110,c+120,350],fill=W)
    d.polygon([(c-104,280),(c+104,280),(c,440)],fill=W)
    d.ellipse([c-48,182,c+48,278],fill=(0,0,0,0))
    # 구멍 투명
def pin_fix(im_path,c1,c2):
    pass
def coins(d):
    c=N//2
    for i,y in enumerate([330,270,210]):
        d.ellipse([c-130,y-40,c+130,y+40],fill=W)
        d.ellipse([c-130,y-40+8,c+130,y+40+8],outline=(255,255,255,140),width=6)
    d.line([(c-60,140),(c+60,140)],fill=W,width=0)
    # 위로 가는 화살표
    d.polygon([(c+150,90),(c+210,160),(c+170,160),(c+170,230),(c+130,230),(c+130,160),(c+90,160)],fill=W)
def crate(d):
    c=N//2
    d.rounded_rectangle([c-150,190,c+150,410],20,outline=W,width=30)
    d.rounded_rectangle([c-170,120,c+170,190],16,fill=W)
    d.rounded_rectangle([c-55,250,c+55,285],12,fill=W)
tile((236,72,72),(245,152,60),crosshair,'icon_extreme.png')
tile((40,170,120),(40,150,190),pin,'icon_field.png')
tile((245,180,40),(232,120,40),coins,'icon_life.png')
tile((80,110,230),(130,80,210),crate,'icon_guild.png')
# 핀 구멍 다시 뚫기 (투명 처리는 위 fill 0 으로 이미 덮어씀 → 타일 배경색이 보이게 다시 칠함)
im=Image.open('icon_field.png')
# 배너
BW,BH=832,128
b=grad(BW,BH,(214,74,86),(120,70,220),diag=True)
ov=Image.new('RGBA',(BW,BH),(0,0,0,0)); od=ImageDraw.Draw(ov)
import random; random.seed(3)
for _ in range(7):
    x,y,r=random.randint(0,BW),random.randint(0,BH),random.randint(15,40); od.ellipse([x-r,y-r,x+r,y+r],fill=(255,255,255,18))
for _ in range(6):
    x,y=random.randint(300,BW),random.randint(10,BH-10); od.text((x,y),'+',fill=(255,255,255,60),font=kr(REG,16))
b.alpha_composite(ov); b=rounded(b,8)
d=ImageDraw.Draw(b)
d.text((48,62),'종합툴',font=kr(BOLD,44),fill='white',anchor='lb')
d.text((48,104),'극한 엘리트 · 필드 방치 · 생활 수익 · 길드 납품',font=kr(REG,26),fill=(255,255,255,225),anchor='lb')
b.save('banner.png')
# 런처 아이콘: 흰색 공구상자
L=Image.new('RGBA',(N,N),(0,0,0,0)); d=ImageDraw.Draw(L); c=N//2
d.rounded_rectangle([60,190,N-60,430],34,outline=W,width=34)
d.rounded_rectangle([c-90,110,c+90,200],30,outline=W,width=30)
d.line([(60,290),(N-60,290)],fill=W,width=30)
d.rounded_rectangle([c-44,262,c+44,330],14,fill=W)
L.resize((128,128),Image.LANCZOS).save('icon_toolkit.png')
