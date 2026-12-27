#!/usr/bin/env python3
"""Regenerate the two pre-release manuals from repository sources.
Requires Python 3, reportlab and DejaVu Sans/Mono fonts (see manual/README.md).
Does not contact providers, GitHub, databases or deployment services.
"""
from pathlib import Path
from xml.sax.saxutils import escape, quoteattr
from collections import defaultdict
import argparse
import csv
import re
import tempfile
from integrate_full_manual import assemble
from reportlab.lib import colors
from reportlab.lib.enums import TA_LEFT
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.pagesizes import A4
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.platypus import (BaseDocTemplate, PageTemplate, Frame, Paragraph, Spacer,
    Table, LongTable, TableStyle, PageBreak, CondPageBreak, KeepTogether, Flowable)
from reportlab.platypus.tableofcontents import TableOfContents

ROOT = Path(__file__).resolve().parent.parent
MANUAL = ROOT / "manual"
DATE = "27 December 2026"
BASE = "70b28885ca826b2e71130e7398d1fddde59f152f"
DOC_BASE = "9359ea6f36ce19d252bd31872a382aced110d345"
URL = "https://github.com/Confluxor/confluxor/blob/main/"
NAVY = colors.HexColor("#12263B")
INK = colors.HexColor("#1F3447")
TEAL = colors.HexColor("#007C83")
MUTED = colors.HexColor("#506477")
PALE = colors.HexColor("#E9F3F4")
LINE = colors.HexColor("#CBD9E1")
WHITE = colors.white
W, H = A4
WIDTH = W - 94

def fonts(directory):
    for name, f in [("DV","DejaVuSans.ttf"),("DV-Bold","DejaVuSans-Bold.ttf"),
                    ("DV-Italic","DejaVuSans-Oblique.ttf"),("DVM","DejaVuSansMono.ttf")]:
        pdfmetrics.registerFont(TTFont(name, str(directory / f)))
    pdfmetrics.registerFontFamily("DV", normal="DV", bold="DV-Bold", italic="DV-Italic", boldItalic="DV-Bold")

def style(name, font="DV", size=9.6, lead=14, color=INK, **kw):
    return ParagraphStyle(name, fontName=font, fontSize=size, leading=lead, textColor=color,
                          spaceAfter=7, splitLongWords=True, **kw)

def styles():
    return dict(body=style("Body"), small=style("Small",size=8.2,lead=12),
                table=style("Table",size=8.3,lead=11.5), th=style("TH","DV-Bold",8.3,11.5,WHITE),
                h1=style("Chapter","DV-Bold",20,25,NAVY,keepWithNext=True,spaceBefore=5),
                h2=style("Subheading","DV-Bold",12.7,17,TEAL,keepWithNext=True,spaceBefore=10),
                h3=style("Subsection","DV-Bold",10.5,14,NAVY,keepWithNext=True,spaceBefore=8),
                code=style("Code","DVM",8,11,MUTED,backColor=colors.HexColor("#F2F5F7"),borderPadding=6),
                bullet=style("Bullet",leftIndent=13,firstLineIndent=-10),
                toc=style("Contents","DV-Bold",23,28,NAVY),
                cover=style("Cover","DV-Bold",34,41,NAVY),
                intro=style("Intro",size=13,lead=20,color=MUTED),
                kicker=style("Kicker","DV-Bold",10,14,TEAL))

def remote(path, parent=MANUAL):
    if path.startswith(("https://","http://")): return path
    base, sep, frag = path.partition("#")
    if not base: return "#" + frag
    if base.startswith("./"): base=base[2:]
    p = (parent/base).resolve()
    try: rel = p.relative_to(ROOT).as_posix()
    except ValueError: return path
    return (URL.replace("/blob/","/tree/") if p.is_dir() else URL) + rel + (("#"+frag) if sep else "")

def inline(s, parent=MANUAL):
    # Protect supported Markdown inline constructs before escaping literal text.
    tokens=[]
    def stash(t): tokens.append(t); return f"\x01{len(tokens)-1}\x02"
    s=re.sub(r'\[([^\]]+)\]\(([^)]+)\)',lambda m:stash(f'<link href={quoteattr(remote(m[2],parent))} color="#007C83">{escape(m[1])}</link>'),s)
    s=re.sub(r'`([^`]+)`',lambda m:stash(f'<font name="DVM">{escape(m[1])}</font>'),s)
    s=re.sub(r'\*\*([^*]+)\*\*',lambda m:stash(f'<b>{escape(m[1])}</b>'),s)
    s=escape(s).replace("—"," - ").replace("–","-").replace("‑","-")
    return re.sub(r'\x01(\d+)\x02',lambda m:tokens[int(m[1])],s)

def p(text, st, parent=MANUAL): return Paragraph(inline(str(text),parent),st)

class Diagram(Flowable):
    diagrams={
      "architecture":("Control plane and trust boundaries",[
        ("CLI / portal","Authorized user session"),("Management / Worker","Admission, dispatch, recovery"),
        ("Core contracts","Policy, scheduling, review"),("PostgreSQL","Durable state and evidence"),
        ("Provider adapters","Qualified route and limits"),("Source / delivery","Exact capture and draft PR")]),
      "authority":("Authority travels with the operation",[
        ("Identity","OS account or managed session"),("Membership","Workspace and project scope"),
        ("Intent + seal","Current issue and operation"),("Grant","Recipient, budget and capacity"),
        ("Checks + review","Exact candidate evidence"),("Human approval","Separate draft publication")]),
      "build":("Build: bounded revision and separate delivery",[
        ("Issue / intent","Authorized revision and seal"),("Author / revision","Scoped candidate materialization"),
        ("Candidate checks","Optional per-round evidence"),("Independent review","Reject, revise or accept"),
        ("Final checks","Required exact-candidate pass"),("Exact human approval","Draft only, then GitHub review")]),
      "funding":("Provider selection and accounting",[
        ("Sealed route","Model, recipient and capability"),("Effective grant","Funding and stage constraints"),
        ("Reservation","Durable bounded capacity"),("Dispatch","Evidence of actual send"),
        ("Settlement","Attribute use or preserve uncertainty"),("Recovery / stop","Reconcile before new effect")]),
      "release":("Release gates - public source is not release",[
        ("V09-V09.3","Historical accepted scopes"),("V10","Docs and supply chain"),
        ("V11","Strict governance and freeze"),("V12","Independent assurance"),
        ("V12.1","Actual provider and hosted acceptance"),("V13","Distribution + owner approval")])}
    def __init__(self,kind):
        Flowable.__init__(self); self.kind=kind; self.width=WIDTH; self.height=212
    def draw(self):
        c=self.canv; title, nodes=self.diagrams[self.kind]
        c.setFillColor(NAVY); c.setFont("DV-Bold",10); c.drawString(0,195,title)
        bw=(self.width-42)/3; bh=63
        if self.kind=="architecture":
            c.setStrokeColor(TEAL);c.setLineWidth(1.3)
            centers=[(i*(bw+21)+bw/2,115) for i in range(3)]
            c.line(centers[0][0]+bw/2,146,centers[1][0]-bw/2,146);c.line(centers[1][0]+bw/2,146,centers[2][0]-bw/2,146)
            c.line(centers[1][0],115,centers[1][0],103)
            c.line(centers[0][0],103,centers[2][0],103)
            for cx,_ in centers:c.line(cx,103,cx,95)
        for i,(a,b) in enumerate(nodes):
            row=i//3; col=i%3 if row==0 or self.kind=="architecture" else 2-i%3; x=col*(bw+21); y=115-row*83
            c.setFillColor(PALE); c.setStrokeColor(LINE); c.roundRect(x,y,bw,bh,7,stroke=1,fill=1)
            par=Paragraph(f'<b>{escape(a)}</b><br/>{escape(b)}',style("Node",size=8.6,lead=11))
            _,ph=par.wrap(bw-14,bh-12); par.drawOn(c,x+7,y+(bh-ph)/2)
            if i<5 and self.kind!="architecture":
                c.setStrokeColor(TEAL); c.setFillColor(TEAL); c.setLineWidth(1.5)
                if i==2:
                    cx=x+bw/2; c.line(cx,y,cx,y-16); path=c.beginPath(); path.moveTo(cx,y-19);path.lineTo(cx-3,y-13);path.lineTo(cx+3,y-13)
                else:
                    direction=1 if row==0 else -1; start=x+bw if direction==1 else x; end=start+direction*19; yy=y+bh/2
                    c.line(start,yy,end-direction*4,yy); path=c.beginPath(); path.moveTo(end,yy);path.lineTo(end-direction*6,yy+3);path.lineTo(end-direction*6,yy-3)
                path.close(); c.drawPath(path,fill=1,stroke=0)
        if self.kind=="build":
            c.setFillColor(MUTED);c.setFont("DV",8);c.drawString(0,11,"Revision only under sealed policy; failed required checks or rejected review block delivery.")
        elif self.kind=="release":
            c.setFillColor(MUTED);c.setFont("DV",8);c.drawString(0,11,"Each gate concerns an exact candidate and applicable independent evidence.")

class ManualDoc(BaseDocTemplate):
    def __init__(self,path,label,S):
        BaseDocTemplate.__init__(self,str(path),pagesize=A4,leftMargin=47,rightMargin=47,topMargin=60,bottomMargin=49,
                                  title=label,author="Confluxor",subject="Pre-release engineering documentation",invariant=1,
                                  pageCompression=1)
        self.label=label; self.S=S;self.heading_no=0
        frame=Frame(47,49,WIDTH,H-109,leftPadding=0,rightPadding=0,topPadding=0,bottomPadding=0)
        self.addPageTemplates(PageTemplate(id="main",frames=[frame],onPage=self.header))
    def beforeDocument(self):
        self.heading_no=0
    def header(self,c,doc):
        c.setTitle(self.label);c.setAuthor("Confluxor")
        c.setStrokeColor(LINE);c.line(47,H-42,W-47,H-42);c.line(47,36,W-47,36)
        c.setFont("DV-Bold",8);c.setFillColor(TEAL);c.drawString(47,H-31,"CONFLUXOR / V1")
        c.setFont("DV",8);c.setFillColor(MUTED);c.drawRightString(W-47,H-31,self.label.upper())
        c.drawString(47,23,"PRE-RELEASE  |  "+DATE);c.drawRightString(W-47,23,f"{doc.page:03d}")
    def afterFlowable(self,f):
        if isinstance(f,Paragraph) and getattr(f,"chapter_level",None) is not None:
            level=f.chapter_level; title=f.getPlainText(); key=f"h-{self.heading_no}";self.heading_no+=1
            self.canv.bookmarkPage(key)
            self.canv.addOutlineEntry(title,key,level=level,closed=False)
            self.notify("TOCEntry",(level,title,self.page,key))

def table(rows,S,widths=None, parent=MANUAL):
    if not rows:return Spacer(1,1)
    n=max(len(x) for x in rows)
    if widths is None:
        widths=[WIDTH/n]*n if n!=2 else [WIDTH*.31,WIDTH*.69]
    data=[]
    for i,row in enumerate(rows):
        data.append([p(cell,S["th" if i==0 else "table"],parent) for cell in row]+[p("",S["table"])]*(n-len(row)))
    t=LongTable(data,colWidths=widths,repeatRows=1,hAlign="LEFT",splitByRow=1,splitInRow=1)
    t.setStyle(TableStyle([("BACKGROUND",(0,0),(-1,0),NAVY),("ROWBACKGROUNDS",(0,1),(-1,-1),[WHITE,colors.HexColor("#F1F6F8")]),
       ("VALIGN",(0,0),(-1,-1),"TOP"),("LINEBELOW",(0,0),(-1,0),.6,TEAL),
       ("BOTTOMPADDING",(0,0),(-1,-1),6),("TOPPADDING",(0,0),(-1,-1),5),("LEFTPADDING",(0,0),(-1,-1),7),("RIGHTPADDING",(0,0),(-1,-1),7)]))
    return t

def refs(paths,S):
    links=[]
    for rel in paths:
        if not (ROOT/rel).exists(): raise ValueError("Missing reference: "+rel)
        links.append(f'<link href={quoteattr((URL.replace("/blob/","/tree/") if (ROOT/rel).is_dir() else URL)+rel)} color="#007C83">{escape(rel)}</link>')
    return [Paragraph("<b>Sources:</b> "+ " | ".join(links),S["small"])]

def include(spec):
    rel,sep,title=spec.partition("#"); path=ROOT/rel; s=path.read_text()
    if not sep:return s,path.parent
    lines=s.splitlines(); match=None
    for i,line in enumerate(lines):
        m=re.match(r"^(#{1,6})\s+(.+)",line)
        if m and m[2].strip()==title:match=(i,len(m[1]));break
    if not match:raise ValueError("Missing include heading: "+spec)
    i,level=match; end=len(lines)
    for j in range(i+1,len(lines)):
        m=re.match(r"^(#{1,6})\s+",lines[j])
        if m and len(m[1])<=level:end=j;break
    return "\n".join(lines[i:end]),path.parent

def routes(S):
    rows=[["Verb / registration expression","Source registration"]]
    base=ROOT/"src/Confluxor.Worker/Management"
    for f in sorted(base.rglob("*.cs")):
        content=f.read_text()
        constants=dict(re.findall(r'\b(?:const\s+string|var|string)\s+(\w+)\s*=\s*"([^"\n]*)"\s*;',content))
        for m in re.finditer(r'\.Map(Get|Post|Put|Delete|Patch)\(\s*([^,\n]+)',content):
            raw=m[2].strip(); terms=[t.strip() for t in raw.split("+")]
            vals=[t[1:-1] if t.startswith('"') and t.endswith('"') else constants.get(t) for t in terms]
            expr="".join(vals) if all(v is not None for v in vals) else raw
            rel=f.relative_to(ROOT).as_posix(); ln=content[:m.start()].count("\n")+1
            rows.append([m[1].upper()+" "+expr,f"[{f.name}:{ln}]({URL+rel}#L{ln})"])
    return [p(f"{len(rows)-1} matching registration expressions. Review the linked handler for body, authorization and response contracts.",S["body"]),table(rows,S,[WIDTH*.66,WIDTH*.34])]

def cli(S):
    s=(ROOT/"tools/ConfluxorCli/CommandHelp.cs").read_text()
    catalog=s.split('private const string Catalog = """',1)[1].split('"""',1)[0]
    rows=[["Command and operands","Kind / description"]]
    for line in catalog.splitlines():
        if not line.strip():continue
        path,kind,paging,ops,desc=line.strip().split("|",4)
        rows.append([path+(" "+ops if ops else ""),kind+" / "+desc])
    return [p(f"{len(rows)-1} syntax forms in the current catalogue.",S["body"]),table(rows,S,[WIDTH*.49,WIDTH*.51])]

def settings(S):
    hits=defaultdict(set)
    for f in sorted((ROOT/"src/Confluxor.Worker").rglob("*.cs")):
        content=f.read_text()
        for m in re.finditer(r'"(CONFLUXOR_[A-Z0-9_]+)"',content):
            hits[m[1]].add(f.relative_to(ROOT).as_posix())
    rows=[["Accessed name (may be relative)","Example source"]]
    for key,files in sorted(hits.items()):
        chosen=sorted(files)[0];rows.append([key,f"[{Path(chosen).name}]({URL+chosen})"+(f" (+{len(files)-1} others)" if len(files)>1 else "")])
    return [p(f"{len(rows)-1} unique literal CONFLUXOR_ names in Worker source; these may include settings, aliases and labels. Constructed names and other configuration APIs are not exhaustively indexed.",S["body"]),table(rows,S)]

def matrix():
    with (ROOT/"docs/audit/v1-requirements-matrix.csv").open(newline="") as f:return list(csv.DictReader(f))

def acceptance(S):
    groups=defaultdict(list)
    for r in matrix():
        ids=re.findall(r"L121-\d+",r.get("v12_1_external_gates",""))
        for g in ids:groups[g].append(r["id"])
    rows=[["Gate ID","Original requirement IDs linked by matrix"]]+[[g,", ".join(ids)] for g,ids in sorted(groups.items())]
    return [p("V12.1 mapping from the historical matrix; the current execution contract specifies exact gates, criteria and applicability.",S["body"]),table(rows,S)]

def requirements(S):
    rows=[["ID / category","Original intent and recorded external disposition"]]
    for r in matrix():
        rows.append([r["id"]+" / "+r["category"],r["intent"]+" | "+(r.get("v12_1_external_disposition") or "Consult matrix for disposition.")])
    return [p(f"{len(rows)-1} matrix requirements; not a certification of their implementation.",S["body"]),table(rows,S,[WIDTH*.30,WIDTH*.70])]

def adrs(S):
    rows=[["ADR","Source decision"]]
    for f in sorted((ROOT/"docs/adr").glob("*.md")):
        heading=next((l.lstrip("# ").strip() for l in f.read_text().splitlines() if l.startswith("# ")),f.stem)
        rows.append([f.stem.split("-")[0],f"[{heading}]({URL+f.relative_to(ROOT).as_posix()})"])
    return [p("Architecture decision directory",S["h2"]),table(rows,S,[WIDTH*.13,WIDTH*.87])]

def render_md(text,S,parent=MANUAL,top=True,compact=False):
    lines=text.splitlines();out=[]; i=0; chapter=0
    while i<len(lines):
        line=lines[i].strip();i+=1
        if not line:continue
        if line.startswith("@"):
            cmd,*args=line.split(maxsplit=1); arg=args[0] if args else ""
            if cmd=="@diagram": out.append(Diagram(arg))
            elif cmd=="@refs":out.extend(refs(arg.split(),S))
            elif cmd=="@include":
                content,par=include(arg);out.extend([p("Source excerpt (retain its recorded scope): "+arg,S["small"]),*render_md(content,S,parent=par,top=False)])
                out.extend(refs([arg.split("#")[0]],S))
            elif cmd in ("@routes","@cli","@settings","@acceptance","@requirements","@adrs"):out.extend(globals()[cmd[1:]](S))
            else:raise ValueError("Unknown directive: "+line)
            continue
        if line.startswith("```"):
            lang=line[3:].strip();code=[]
            while i<len(lines) and not lines[i].strip().startswith("```"):code.append(lines[i]); i+=1
            i+=1
            if lang=="mermaid":
                out.append(p("Source includes a Mermaid diagram; use the linked Markdown for its full form.",S["small"]))
            else:
                for l in code:
                    out.append(Paragraph(escape(l).replace(" ","&nbsp;"),S["code"]))
            continue
        h=re.match(r"^(#{1,6})\s+(.+)",line)
        if h:
            level=len(h[1])
            if top and level==1:continue
            if top and level==2:
                if chapter:out.append(CondPageBreak(210) if compact else PageBreak())
                chapter+=1;f=p(h[2],S["h1"],parent);f.chapter_level=0;out.append(f)
            elif top and level==3:
                f=p(h[2],S["h2"],parent);f.chapter_level=1;out.append(f)
            else:out.append(p(h[2],S["h3" if level>2 else "h2"],parent))
            continue
        if line.startswith("|") and i<len(lines) and re.match(r"^\s*\|?\s*:?-{3}",lines[i]):
            rows=[[c.strip() for c in re.split(r"(?<!\\)\|",line.strip("|"))]];i+=1
            while i<len(lines) and lines[i].strip().startswith("|"):
                rows.append([c.strip() for c in re.split(r"(?<!\\)\|",lines[i].strip().strip("|"))]);i+=1
            # Bound unusual included table structures; retain source text in rows.
            if max(map(len,rows))>5:
                for row in rows[1:]:out.append(p("; ".join(row),S["small"],parent))
            else:out.extend([table(rows,S,parent=parent),Spacer(1,7)])
            continue
        if re.match(r"^[-*]\s+",line):
            out.append(p("• "+line[2:],S["bullet"],parent));continue
        if re.match(r"^\d+\.\s+",line):
            out.append(p(line,S["bullet"],parent));continue
        if line.startswith(">"):line=line.lstrip("> ")
        # Join soft-wrapped Markdown paragraphs.
        parts=[line]
        while i<len(lines):
            nxt=lines[i].strip()
            if not nxt or re.match(r"^(#|\||```|@|>|[-*]\s|\d+\.\s)",nxt):break
            parts.append(nxt);i+=1
        out.append(p(" ".join(parts),S["body"],parent))
    return out

def build(source,target,label,subtitle,S):
    doc=ManualDoc(target,label,S)
    toc=TableOfContents(); toc.levelStyles=[style("TOC0","DV-Bold",10,17,NAVY,leftIndent=0,spaceBefore=3),
                                          style("TOC1","DV",9,13,MUTED,leftIndent=18)]
    cover=[Spacer(1,95),p("ENGINEERING / PRE-RELEASE SOURCE",S["kicker"]),
           p(label,S["cover"]),p(subtitle,S["intro"]),Spacer(1,36),
           table([["Edition","Scope"],[DATE,"Repository Confluxor/confluxor; documentation baseline"],["Runtime source baseline",BASE],["Documentation / licence baseline",DOC_BASE],["Release status","Active development. Use at your own risk. Not a product release or acceptance certificate."]],S),Spacer(1,29),
           p("Source links follow the repository main branch after integration. Historical acceptance remains bound to the source revisions recorded in the canonical evidence.",S["body"]),
           p("Prepared for engineers, reviewers and maintainers. Current GitHub issues, rules, source and owner decisions take precedence over this snapshot.",S["body"]),
           PageBreak(),p("Contents",S["toc"]),p("Select a chapter or use the PDF bookmarks. Source links open the corresponding repository reference.",S["body"]),toc,PageBreak()]
    doc.multiBuild(cover+render_md(source.read_text(),S,compact=False))

def main():
    ap=argparse.ArgumentParser();ap.add_argument("--font-dir",type=Path,default=Path("/usr/share/fonts/truetype/dejavu"));ap.add_argument("--output-dir",type=Path,default=MANUAL)
    args=ap.parse_args();fonts(args.font_dir); S=styles();args.output_dir.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        supplement=Path(tmp)/"current-chapter-updates.pdf"
        build(MANUAL/"engineering-manual.md",supplement,"Engineering manual: current updates","Architecture, interfaces, operations and evidence-bound delivery",S)
        assemble(supplement,args.output_dir/"Confluxor-V1-Engineering-Manual.pdf",args.output_dir/"engineering-manual-page-reconciliation.csv")
    build(MANUAL/"onboarding-handbook.md",args.output_dir/"Confluxor-V1-Engineering-Onboarding-Handbook.pdf","Engineering onboarding handbook","Shared foundation and six engineering workstream playbooks",S)
if __name__=="__main__":main()
