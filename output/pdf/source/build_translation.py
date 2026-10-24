from pathlib import Path
import re, html, subprocess
from PIL import Image as PILImage, ImageOps, ImageDraw
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.lib import colors
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.enums import TA_LEFT, TA_CENTER
from reportlab.lib.pagesizes import A4
from reportlab.platypus import (BaseDocTemplate, PageTemplate, Frame, Paragraph,
    Spacer, PageBreak, Image, Table, TableStyle, KeepTogether, Flowable)
from reportlab.platypus.tableofcontents import TableOfContents
from pypdf import PdfReader, PdfWriter

ROOT = Path(__file__).resolve().parents[3]
TMP = ROOT / 'tmp/pdfs'
TMP.mkdir(parents=True, exist_ok=True)
OUT = ROOT / 'output/pdf'
OUT.mkdir(parents=True, exist_ok=True)
SOURCE = Path('C:/Users/user/Archive/Downloads/Documents/hfFluid.pdf')
if not (TMP/'high-11.png').exists():
    subprocess.run(['pdftoppm','-r','220','-png',str(SOURCE),str(TMP/'high')],check=True)
pdfmetrics.registerFont(TTFont('JP', 'C:/Windows/Fonts/BIZ-UDGothicR.ttc', subfontIndex=0))
pdfmetrics.registerFont(TTFont('JPBold', 'C:/Windows/Fonts/BIZ-UDGothicB.ttc', subfontIndex=0))
pdfmetrics.registerFont(TTFont('Latin', 'C:/Windows/Fonts/arial.ttf'))
pdfmetrics.registerFontFamily('JP', normal='JP', bold='JPBold', italic='JP', boldItalic='JPBold')
NAVY = colors.HexColor('#17364b')
TEAL = colors.HexColor('#167d8d')
INK = colors.HexColor('#26343b')
MUTED = colors.HexColor('#62717c')
STYLES = {
 'body': ParagraphStyle('body', fontName='JP', fontSize=9.7, leading=16.7, textColor=INK,
       wordWrap='CJK', spaceAfter=8, splitLongWords=True),
 'h1': ParagraphStyle('h1', fontName='JPBold', fontSize=17, leading=25, textColor=NAVY,
       wordWrap='CJK', spaceBefore=13, spaceAfter=14, keepWithNext=True),
 'h2': ParagraphStyle('h2', fontName='JPBold', fontSize=12, leading=19, textColor=TEAL,
       wordWrap='CJK', spaceBefore=14, spaceAfter=8, keepWithNext=True),
 'h3': ParagraphStyle('h3', fontName='JPBold', fontSize=10.3, leading=17, textColor=NAVY,
       wordWrap='CJK', spaceBefore=10, spaceAfter=6, keepWithNext=True),
 'caption': ParagraphStyle('caption', fontName='JP', fontSize=8.2, leading=13.8,
       textColor=MUTED, wordWrap='CJK', spaceAfter=12),
 'note': ParagraphStyle('note', fontName='JP', fontSize=9.1, leading=15.6,
       textColor=INK, wordWrap='CJK', spaceAfter=0),
 'code': ParagraphStyle('code', fontName='JP', fontSize=8.1, leading=13.3,
       textColor=NAVY, wordWrap='CJK', spaceAfter=0),
 'ref': ParagraphStyle('ref', fontName='JP', fontSize=8.2, leading=13.5,
       textColor=INK, wordWrap='CJK', spaceAfter=8),
 'cell': ParagraphStyle('cell', fontName='JP', fontSize=8.2, leading=13,
       textColor=INK, wordWrap='CJK'),
}

# 座標は原文PDFのポイント単位。数式の転記ミスを避けるため原版から切り出す。
CROPS = {
 'eq01_02': (3,(129,430,289,474)),
 'eq03': (3,(379,212,528,234)),
 'eq04': (3,(311,251,528,284)),
 'eq05': (3,(349,300,528,332)),
 'eq06': (3,(349,349,528,381)),
 'eq07': (3,(386,398,528,426)),
 'eq08_09': (3,(340,548,528,595)),
 'eq10_13': (4,(90,298,290,378)),
 'eq14': (5,(318,294,530,326)),
 'eq15_16': (5,(346,369,528,411)),
 'eq17': (5,(311,479,528,519)),
 'eq18': (6,(345,171,531,211)),
 'eq19': (6,(332,663,531,703)),
 'eq20': (7,(77,263,290,286)),
 'breaking': (6,(311,470,527,526)),
 'body_velocity': (8,(80,204,290,246)),
 'fft_strain': (8,(311,551,528,576)),
 'eq21_24': (10,(326,531,532,622)),
 'fig1': (4,(310,81,539,198)),
 'fig2': (4,(310,244,539,373)),
 'fig3': (5,(72,82,298,195)),
 'fig4': (5,(72,245,298,296)),
 'fig5': (7,(72,80,299,183)),
 'fig6': (7,(310,80,540,183)),
 'fig7': (9,(74,84,526,197)),
 'fig8': (11,(72,81,526,354)),
}
for name,(page,box) in CROPS.items():
    im=PILImage.open(TMP/f'high-{page:02d}.png')
    sx,sy=im.width/595.276,im.height/841.89
    im.crop(tuple(round(v*(sx if i%2==0 else sy)) for i,v in enumerate(box))).save(TMP/f'{name}.png')

def rich(s):
    s=html.escape(s)
    s=re.sub(r'\*\*(.+?)\*\*', r'<b>\1</b>', s)
    for ch in ['ŷ','ᵀ','≤','≥']:
        s=s.replace(ch, '<font name="Latin">'+ch+'</font>')
    return s

def para(s, style='body'):
    return Paragraph(rich(s),STYLES[style])

def box(title,body,kind='解説'):
    color=TEAL if kind=='解説' else colors.HexColor('#b17b25') if kind=='注意' else colors.HexColor('#5363a4')
    p=Paragraph(f'<font color="{color.hexval()}"><b>{html.escape(title)}</b></font><br/>{rich(body)}',STYLES['note'])
    t=Table([[p]],colWidths=[487],hAlign='LEFT')
    t.setStyle(TableStyle([('BACKGROUND',(0,0),(-1,-1),colors.HexColor('#f1f7f8') if kind=='解説' else colors.HexColor('#fbf6eb') if kind=='注意' else colors.HexColor('#f3f4fa')),
        ('BOX',(0,0),(-1,-1),0.3,colors.HexColor('#d7e0e3')),
        ('LINEBEFORE',(0,0),(0,-1),3,color),('LEFTPADDING',(0,0),(-1,-1),12),
        ('RIGHTPADDING',(0,0),(-1,-1),12),('TOPPADDING',(0,0),(-1,-1),10),('BOTTOMPADDING',(0,0),(-1,-1),10)]))
    t.spaceAfter=12
    return [t]

def picture(name,caption=None,eq=False):
    im=PILImage.open(TMP/f'{name}.png')
    original_width=CROPS[name][1][2]-CROPS[name][1][0]
    width=min(487,original_width*(1.42 if eq else 1.7))
    pic=Image(str(TMP/f'{name}.png'),width=width,height=width*im.height/im.width)
    pic.hAlign='CENTER'
    els=[Spacer(1,4),pic,Spacer(1,8)]
    if caption: els.append(para(caption,'caption'))
    return KeepTogether(els)

TABLES={
 'table1':([
  ['','Boat','WaterF','PML','Beach','Ocean'],
  ['格子','900×135','128×128','128×128','128×128','256×256'],
  ['平均粒子数','250K','56K','2K','220K','83K']], [72,83,83,83,83,83]),
 'table2':([
  ['場面','Total','HF','Gen','Par','Cou'],
  ['BoatC1','94.50','42.25','5.11','16.18','2.46'],
  ['BoatC2','76.75','25.69','5.11','9.91','2.31'],
  ['BoatC3','73.88','23.25','5.11','8.18','2.24'],
  ['BoatC4','69.75','19.06','5.09','7.55','2.31'],
  ['BoatG','18.05','2.19','1.36','1.15','2.32'],
  ['WaterFG','7.97','0.75','0.82','0.44','0.00'],
  ['PMLG','3.78','0.78','0.13','0.19','0.00'],
  ['BeachG','9.88','0.75','1.87','0.90','0.00'],
  ['OceanG','13.13','1.28','1.16','0.56','3.13']], [92,79,79,79,79,79]),
 'compare':([
  ['項目','論文','REIMUの確認時点の実装'],
  ['粒子の運動','粒子間相互作用なし。重力・抗力による運動。','APIC格子内はP2G・圧力投影・G2P。領域外は弾道運動。'],
  ['砕波の判定','勾配・水位上昇速度・負の曲率をすべて満たす。','勾配・負の曲率・Frのいずれかを満たす。'],
  ['水面への復帰','着水した粒子を戻す。最低年齢等は本文に記載なし。','水面以下、年齢0.1秒超、鉛直速度2未満。'],
  ['復帰時の応答','水深と水平速度を更新。衝突時に泡粒子を生成。','周囲9セルへ体積・水平運動量を分配し、放射状の波の項も加える。'],
  ['SWEの離散化','スタッガード格子。速度移流・高さ積分・速度積分を分割。','hと水平運動量を保持し、HLLフラックス等を用いる。'],
  ['FFT・粒子描画','流れに沿うFFT細波・スクリーンスペース粒子表面。','FFTとSSFRを併用。併用自体は本作だけの特徴ではない。']], [81,203,203]),
}

def table(key):
    data,widths=TABLES[key]
    rows=[[para(v,'cell') for v in row] for row in data]
    t=Table(rows,colWidths=widths,repeatRows=1,hAlign='LEFT')
    t.setStyle(TableStyle([('BACKGROUND',(0,0),(-1,0),colors.HexColor('#e5eff2')),
      ('ROWBACKGROUNDS',(0,1),(-1,-1),[colors.white,colors.HexColor('#f6f8f9')]),
      ('VALIGN',(0,0),(-1,-1),'TOP'),('LINEBELOW',(0,0),(-1,0),.8,TEAL),
      ('LINEBELOW',(0,1),(-1,-1),.3,colors.HexColor('#dbe3e7')),
      ('LEFTPADDING',(0,0),(-1,-1),7),('RIGHTPADDING',(0,0),(-1,-1),7),
      ('TOPPADDING',(0,0),(-1,-1),7),('BOTTOMPADDING',(0,0),(-1,-1),7)]))
    return t

class Document(BaseDocTemplate):
    def __init__(self,path):
        super().__init__(path,pagesize=A4,leftMargin=54,rightMargin=54,topMargin=58,bottomMargin=51,
            title='大規模水域のリアルタイムシミュレーションと微細なディテール - 全文和訳・REIMU比較解説',
            author='原著: Nuttapong Chentanez / Matthias Müller; 日本語訳・補足: Codex')
        self.addPageTemplates(PageTemplate(id='normal',frames=[Frame(54,51,487,733,leftPadding=0,rightPadding=0,topPadding=0,bottomPadding=0)],onPage=self.decorate))
    def decorate(self,c,doc):
        if doc.page==1: return
        c.setStrokeColor(colors.HexColor('#d9e4e8')); c.line(54,801,541,801)
        c.setFont('JP',7.2); c.setFillColor(MUTED)
        c.drawString(54,810,'Chentanez & Müller 2010 | 全文和訳・解説付き')
        c.drawRightString(541,810,'REIMU 学習資料')
        c.line(54,41,541,41)
        c.drawString(54,28,'本文＝原著の翻訳 / 色付き枠＝追加の解説・比較・注意')
        c.drawRightString(541,28,str(doc.page))
    def afterFlowable(self,f):
        if isinstance(f,Paragraph) and f.style.name in ['h1','h2']:
            level=0 if f.style.name=='h1' else 1
            text=f.getPlainText(); key='s'+str(self.seq.nextf('section'))
            if text=='目次': return
            self.canv.bookmarkPage(key)
            self.canv.addOutlineEntry(text,key,level=level,closed=False)
            self.notify('TOCEntry',(level,text,self.page,key))

story=[]
story += [Spacer(1,72),Paragraph('大規模水域の<br/>リアルタイムシミュレーションと<br/>微細なディテール',ParagraphStyle('cover',fontName='JPBold',fontSize=25,leading=39,textColor=NAVY,wordWrap='CJK')),
    Spacer(1,25),Paragraph('Real-time Simulation of Large Bodies of Water<br/>with Small Scale Details',ParagraphStyle('english',fontName='Helvetica',fontSize=13,leading=20,textColor=MUTED)),
    Spacer(1,27),para('Nuttapong Chentanez / Matthias Müller'),para('NVIDIA Corporation / SCA 2010'),Spacer(1,28),
    Paragraph('全文和訳・数式解説・REIMUとの比較',ParagraphStyle('coverlabel',parent=STYLES['h2']))]
story += box('この資料の読み方','本文・図表の説明・アルゴリズムは原文を日本語に訳したものです。青緑の枠は理解のための解説、紫の枠はREIMUとの比較、黄土色の枠は原文や解釈上の注意です。追加部分は原著者の主張ではありません。')
story += [para('非公式の日本語訳 / 私的学習用 / 作成日 2026年10月23日','caption'),para('原文PDFを末尾に収録しています。数式番号・図番号・文献キーは原文と対応します。数式は誤転記を避けるため原版から抜き出して掲載し、必要な記号は本文で説明しています。','caption'),PageBreak()]
story += [para('目次','h1')]
toc=TableOfContents()
toc.levelStyles=[ParagraphStyle('toc0',fontName='JPBold',fontSize=10.3,leading=18,leftIndent=0,firstLineIndent=0,spaceBefore=9,wordWrap='CJK'),
    ParagraphStyle('toc1',fontName='JP',fontSize=9,leading=15,leftIndent=14,firstLineIndent=0,spaceBefore=3,wordWrap='CJK')]
story += [toc,Spacer(1,14),para('原文の節番号を保っています。参考文献と付録の掲載順も原文に対応させています。末尾の「読後ノート」は翻訳ではなく、本作の実装に照らした追加の考察です。','caption'),PageBreak()]

lines=Path(__file__).with_name('translation_ja.md').read_text(encoding='utf-8').splitlines()
buf=[]
def flush():
    if buf:
        story.append(para(''.join(buf)));buf.clear()
i=0
while i<len(lines):
    line=lines[i].strip();i+=1
    if not line: flush();continue
    if line.startswith('# '):
        flush()
        if len(story)>10 and not isinstance(story[-1],PageBreak): story.append(PageBreak())
        story.append(para(line[2:],'h1'))
    elif line.startswith('## '):flush();story.append(para(line[3:],'h2'))
    elif line.startswith('### '):flush();story.append(para(line[4:],'h3'))
    elif line.startswith('@source '):flush();story.append(para(line[8:],'caption'))
    elif line.startswith('@eq '):flush();story.append(picture(line[4:],eq=True))
    elif line.startswith('@fig '):
        flush();key,caption=line[5:].split('|',1);story.append(picture(key,caption))
    elif line.startswith('@table '):flush();story.append(table(line[7:]));story.append(Spacer(1,10))
    elif line.startswith('@note '):
        flush();kind,title,body=line[6:].split('|',2);story.extend(box(title,body,kind))
    elif line.startswith('@code'):
        flush();parts=[]
        while i<len(lines) and lines[i].strip()!='@end':
            code_line=html.escape(lines[i]).replace(' ','&#160;')
            for ch in ['ŷ','ᵀ','≤','≥']:
                code_line=code_line.replace(ch,'<font name="Latin">'+ch+'</font>')
            parts.append(code_line);i+=1
        i+=1
        t=Table([[Paragraph('<br/>'.join(parts),STYLES['code'])]],colWidths=[487])
        t.setStyle(TableStyle([('BACKGROUND',(0,0),(-1,-1),colors.HexColor('#f2f5f7')),('LEFTPADDING',(0,0),(-1,-1),10),('RIGHTPADDING',(0,0),(-1,-1),10),('TOPPADDING',(0,0),(-1,-1),9),('BOTTOMPADDING',(0,0),(-1,-1),9)]))
        t.spaceAfter=12
        story.append(t)
    elif line.startswith('@ref '):flush();story.append(para(line[5:],'ref'))
    elif line.startswith('- '):flush();story.append(para('・'+line[2:]))
    else:buf.append(line)
flush()
story.extend([PageBreak(),para('原文照合用付録','h1'),para('この次のページから、利用者が提供した原文PDF全11ページを収録しています。本文の数式・図・参考文献を、原版のレイアウトで確認できます。'),para('原著: Nuttapong Chentanez and Matthias Müller, Real-time Simulation of Large Bodies of Water with Small Scale Details. Eurographics / ACM SIGGRAPH Symposium on Computer Animation, 2010.'),para('© The Eurographics Association 2010. 翻訳・注釈は原著者によるものではありません。','caption')])
translated=TMP/'translated_body.pdf'
doc=Document(str(translated));doc.multiBuild(story)
writer=PdfWriter(clone_from=str(translated))
original_start=len(writer.pages)
writer.append(str(SOURCE),outline_item='原文PDF（全11ページ）',import_outline=False)
writer.add_metadata({'/Title':'大規模水域のリアルタイムシミュレーションと微細なディテール | 全文和訳・解説付き','/Author':'原著: Nuttapong Chentanez and Matthias Müller / 翻訳・注釈: Codex','/Subject':'全文和訳、数式、図表、REIMUとの比較、原文照合用付録'})
target=OUT/'hfFluid_全文和訳_解説付き.pdf'
with target.open('wb') as f: writer.write(f)
print('OUTPUT',target)
print('TRANSLATED_PAGES',original_start,'TOTAL_PAGES',len(writer.pages))
print('CHARS',len(Path(__file__).with_name('translation_ja.md').read_text(encoding='utf-8')))
