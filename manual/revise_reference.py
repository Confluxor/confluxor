"""Render one integrated technical reference from the detailed source PDF.
The original layout is retained where valid. Inline replacements are checked
against exact original wording, and new technical subjects are inserted in
their relevant chapters. No historical/correction edition is embedded.
"""
import argparse,csv,json,re,subprocess
from pathlib import Path
import fitz

ROOT=Path(__file__).resolve().parent.parent
MAN=ROOT/'manual'
OLD_PDF='70b28885ca826b2e71130e7398d1fddde59f152f'
OLD_SOURCE='a9815508ad08735e97e9e0b3edda28052519065a'
CURRENT='2aa7ed11b98f6399d03a5e2f20f88f150d65f91e'
RUNTIME=OLD_PDF
REPO='https://github.com/Confluxor/confluxor'
OLD_REPO='https://github.com/mmeshref/confluxor'
W,H=680,956
STARTS=[3,11,24,32,46,59,72,82,89,95,113,137,145,150,165,180,201]
CHAPTERS=['Architecture and scope','Installation and operations','Authority and governance','Engineering workflows','Scheduling and inference','Persistence and data model','Worked HTTP journey','Installation API contracts','Observability API contracts','HTTP endpoint directory','Command-line reference','Worker settings','Verification and regression testing','Release plan and GitHub scope','Acceptance register','Requirements and decisions']
DARK=(.07,.16,.13); GREEN=(.05,.36,.30); GRAY=(.29,.37,.34); PALE=(.91,.95,.91); WHITE=(1,1,1)
FONTS={'Inter-Regular':'inter/Inter_400Regular.ttf','Inter-Bold':'inter/Inter_700Bold.ttf','DMMono-Regular':'dm-mono/DMMono_400Regular.ttf'}
NAMES={'Inter-Regular':'IR','Inter-Bold':'IB','DMMono-Regular':'DM'}
def git(*args):return subprocess.check_output(['git','-C',str(ROOT),*args])
def tree(ref):
 return {line.split('\t',1)[1]:line.split('\t',1)[0].split()[2] for line in git('ls-tree','-r',ref).decode().splitlines()}
def norm(s):return ' '.join(s.split())
def rgb(c):return ((c>>16&255)/255,(c>>8&255)/255,(c&255)/255)
FONTDIR=Path("/usr/share/fonts/truetype/artifacts")
def addfonts(page,fontdir):
 global FONTDIR
 FONTDIR=fontdir
 for k,f in FONTS.items():page.insert_font(fontname=NAMES[k],fontfile=str(fontdir/f))
def put(page,rect,txt,font,size,col,align=0,minimum=None):
 # Try exact type size first, then a small fit adjustment. Never silently omit text.
 minimum=minimum or size*.80
 while size>=minimum-.001:
  shape=page.new_shape()
  rem=shape.insert_textbox(rect,txt,fontname=font,fontfile=str(FONTDIR/FONTS[next(k for k,v in NAMES.items() if v==font)]),fontsize=size,color=col,align=align,lineheight=1.18)
  if rem>=-.001:shape.commit();return size
  size-=.2
 raise ValueError(f'Page {page.number+1} overflow: {txt[:110]} rectangle {rect}')
def spans(page):
 for b in page.get_text('dict')['blocks']:
  for l in b.get('lines',[]):
   s=''.join(x['text'] for x in l['spans'])
   yield (s,fitz.Rect(l['bbox']),l['spans'][0],b['bbox'])
def patch(page,old,new):
 if old==new:return
 # Select exact visible line sequence; match paragraphs within a table cell separately.
 ls=list(spans(page)); target=norm(old)
 candidates=[]
 for i in range(len(ls)):
  text=''
  for j in range(i,min(i+20,len(ls))):
   text=norm(text+' '+ls[j][0])
   if target in text:
    start=text.index(target); end=start+len(target)
    # Only use minimal matching run. Prefer matching a whole line/paragraph.
    candidates.append((len(text)-len(target),i,j,text,start,end));break
   if len(text)>len(target)+350:break
 if not candidates:raise ValueError(f'Page {page.number+1} missing edit {old[:110]}')
 _,i,j,body,start,end=min(candidates)
 lines=ls[i:j+1]
 if len(lines)>1 and max(x[1].x0 for x in lines)-min(x[1].x0 for x in lines)>45:
  raise ValueError(f'Page {page.number+1} edit spans different cells: {old[:80]}')
 repl=body[:start]+new+body[end:]
 rect=fitz.Rect(lines[0][1])
 for _,r,_,_ in lines[1:]:rect|=r
 first=lines[0][2]; font=NAMES.get(first['font'],'IR'); size=first['size'];col=rgb(first['color'])
 # A block of body text may use all of the remaining column. For narrow left
 # table labels and centered diagram text, preserve its original boundaries.
 right=min(638,rect.x1+3)
 if rect.x0>=40 and rect.x0<60 and len(lines)>1:right=638
 elif rect.x0>=220 and len(lines)>1:right=min(638,max(right,rect.x1+6))
 if len(lines)==1 and rect.x0<100 and rect.y0<180:right=638
 if len(lines)==1 and 170<rect.x0<230:right=638
 if len(lines)==1 and rect.x0>=105 and rect.y0>=841:right=638
 # Keep text boxes within original line heights and use original font/color.
 box=fitz.Rect(rect.x0,rect.y0,right,rect.y1+3)
 for _,r,_,_ in lines:page.add_redact_annot(r,fill=False,cross_out=False)
 page.apply_redactions(images=0,graphics=0,text=0)
 put(page,box,repl,font,size,col)
def map_uri(uri,oldtree,newtree):
 uri=uri.replace(OLD_REPO,REPO)
 m=re.match(re.escape(REPO)+r'/(blob|tree)/'+OLD_SOURCE+r'/([^#?]+)(.*)',uri)
 if m:
  kind,path,frag=m.groups()
  if path in newtree:return f'{REPO}/{kind}/{CURRENT}/{path}'+(frag if oldtree.get(path)==newtree.get(path) else '')
  # Directory link or genuinely historical lineage.
  if any(x.startswith(path.rstrip('/')+'/') for x in newtree):return f'{REPO}/tree/{CURRENT}/{path}'
 return uri
def anchor(p,rect,target):
 if isinstance(target,int):p.insert_link({'kind':fitz.LINK_GOTO,'from':rect,'page':target,'to':fitz.Point(0,0)})
 else:p.insert_link({'kind':fitz.LINK_URI,'from':rect,'uri':target})
def footer(p,n,total,fontdir):
 addfonts(p,fontdir)
 p.add_redact_annot(fitz.Rect(40,918,640,941),fill=False,cross_out=False)
 p.apply_redactions(images=0,graphics=0,text=0)
 put(p,fitz.Rect(42,921,480,940),'PRE-RELEASE  /  27 DEC 2026  /  '+RUNTIME[:12],'DM',9.6,GRAY)
 put(p,fitz.Rect(530,921,638,940),f'{n:03d}   /   {total:03d}','DM',9.6,GRAY,align=2)
def shell(p,ch,title,subtitle,fontdir):
 addfonts(p,fontdir)
 p.draw_rect(fitz.Rect(0,0,W,48),color=None,fill=DARK)
 put(p,fitz.Rect(42,11,270,42),'Confluxor','IB',25,WHITE)
 put(p,fitz.Rect(360,15,638,37),'V1    /    ENGINEERING MANUAL','DM',10.8,(.76,.86,.68),align=2)
 put(p,fitz.Rect(42,66,480,86),f'{ch+1:02d}   /   {CHAPTERS[ch].upper()}','DM',10.8,GRAY)
 put(p,fitz.Rect(520,66,638,86),'CONTENTS   +','DM',10.8,GRAY,align=2)
 put(p,fitz.Rect(42,93,638,132),title,'IB',27,DARK)
 put(p,fitz.Rect(42,138,638,185),subtitle,'IR',13.6,GRAY)
 p.draw_line((42,908),(638,908),color=(.69,.77,.73),width=.7)
def extra(p,entry,ch,fontdir):
 shell(p,ch,entry['title'],entry['subtitle'],fontdir)
 y=202
 for label,body in entry['sections']:
  put(p,fitz.Rect(42,y,638,y+24),label,'IB',15.5,DARK);y+=29
  # Compute precise wrapping using the same embedded font.
  f=fitz.Font(fontfile=str(fontdir/FONTS['Inter-Regular']))
  sz=13.0; lines=0
  for para in body.split('\n'):
   line=''
   for word in para.split():
    t=(line+' '+word).strip()
    if f.text_length(t,fontsize=sz)>590:lines+=1;line=word
    else:line=t
   lines+=1
  h=max(23,lines*16.5+5)
  put(p,fitz.Rect(42,y,638,y+h),body,'IR',sz,DARK);y+=h+16
  if y>825:raise ValueError(f'New reference page too dense: {entry["title"]} {y}')
 for i,path in enumerate(entry['sources']):
  if not (ROOT/path).exists():raise ValueError('Missing source '+path)
  yy=844+i*13
  put(p,fitz.Rect(105,yy,638,yy+14),path,'DM',8.7,GREEN)
  anchor(p,fitz.Rect(104,yy,638,yy+13),REPO+'/blob/'+CURRENT+'/'+path)
 put(p,fitz.Rect(42,844,100,861),'SOURCE','DM',9.2,GRAY)
def main(output,register,fontdir):
 old=fitz.open(stream=git('show',f'{OLD_PDF}:manual/Confluxor-V1-Engineering-Manual.pdf'),filetype='pdf')
 base=fitz.open(stream=old.tobytes(),filetype='pdf')
 original_links=[p.get_links() for p in old]
 oldtree=tree(OLD_SOURCE);newtree=tree(CURRENT)
 amendments=json.loads((MAN/'reference-edits.json').read_text())
 additions=json.loads((MAN/'reference-topics.json').read_text())
 for n,changes in amendments.items():
  p=base[int(n)-1];addfonts(p,fontdir)
  for before,after in changes:patch(p,before,after)
 # Inline source references: remove obsolete line-number display where source changed.
 for n,p in enumerate(base):
  if n<2:continue
  addfonts(p,fontdir)
  for l in original_links[n]:
   uri=l.get('uri','');m=re.match(re.escape(OLD_REPO)+r'/blob/'+OLD_SOURCE+r'/([^#?]+)(#L\d+(?:-L\d+)?)$',uri)
   if not m or oldtree.get(m[1])==newtree.get(m[1]):continue
   r=l['from']
   if r.y0<840 or r.y0>907:continue
   label=p.get_textbox(r)
   if m[2] not in label:continue
   # Remove just the obsolete locator; file remains linked at the reviewed revision.
   for sr in p.search_for(m[2],clip=fitz.Rect(r.x0,r.y0-2,r.x1,r.y1+2)):
    p.add_redact_annot(sr,fill=False,cross_out=False)
   p.apply_redactions(images=0,graphics=0,text=0)
 out=fitz.open();out.new_page(width=W,height=H);out.new_page(width=W,height=H)
 mapping={0:0,1:1};ordered=[];ranges=[];new_page_map=[]
 for ch in range(16):
  first=len(out)
  for n in range(STARTS[ch],STARTS[ch+1]):
   out.insert_pdf(base,from_page=n-1,to_page=n-1,links=False,annots=False)
   mapping[n-1]=len(out)-1;ordered.append((n,len(out)-1))
   for entry in additions.get(str(n),[]):
    p=out.new_page(width=W,height=H);extra(p,entry,ch,fontdir)
    new_page_map.append((p.number,ch,entry['title']))
  ranges.append((first,len(out)-1))
 total=len(out)
 for p in out:
  if p.number>=2:footer(p,p.number+1,total,fontdir)
 # New cover and single linked contents.
 p=out[0];addfonts(p,fontdir)
 p.draw_rect(fitz.Rect(0,0,W,H),color=None,fill=DARK)
 put(p,fitz.Rect(44,55,636,94),'Confluxor','IB',34,WHITE)
 put(p,fitz.Rect(44,156,636,302),'Engineering\nmanual','IB',58,WHITE)
 put(p,fitz.Rect(44,329,636,422),'Architecture, workflows, interfaces, operations and release criteria','IR',21,(.82,.90,.78))
 p.draw_rect(fitz.Rect(44,495,636,644),color=None,fill=(.10,.23,.19))
 put(p,fitz.Rect(61,511,619,547),'V1  /  PUBLIC PRE-RELEASE','IB',19,WHITE)
 put(p,fitz.Rect(61,560,619,632),f'27 December 2026  |  {total} pages\nRuntime source: {RUNTIME}\nDocumentation source: {CURRENT}','DM',11.1,(.82,.90,.78))
 put(p,fitz.Rect(44,733,636,830),'Active development. Public source is not an official product release. Verify the exact candidate and applicable authority before external effects.','IR',15,(.82,.90,.78))
 put(p,fitz.Rect(44,860,636,900),'Contents  +','IB',19,WHITE);anchor(p,fitz.Rect(44,855,250,903),1)
 p=out[1];addfonts(p,fontdir)
 p.draw_rect(fitz.Rect(0,0,W,48),color=None,fill=DARK)
 put(p,fitz.Rect(42,11,340,42),'Confluxor','IB',25,WHITE)
 put(p,fitz.Rect(42,80,638,126),'Contents','IB',34,DARK)
 put(p,fitz.Rect(42,136,638,177),'Select a chapter below or use the PDF bookmarks for individual technical subjects.','IR',13.6,GRAY)
 for ch,(a,b) in enumerate(ranges):
  y=189+ch*42
  if ch%2==0:p.draw_rect(fitz.Rect(42,y,638,y+40),color=None,fill=PALE)
  put(p,fitz.Rect(52,y+8,91,y+33),f'{ch+1:02d}','DM',13,GREEN)
  put(p,fitz.Rect(98,y+8,525,y+33),CHAPTERS[ch],'IB',14,DARK)
  put(p,fitz.Rect(531,y+8,628,y+33),f'{a+1:03d} - {b+1:03d}','DM',12,GREEN,align=2)
  anchor(p,fitz.Rect(42,y,638,y+40),a)
 footer(p,2,total,fontdir)
 # Map every original body link, including navigation. Remove stale footer URLs.
 for n,index in ordered:
  p=out[index]
  for l in original_links[n-1]:
   r=l['from']
   if r.y0>=917:continue
   if l['kind']==fitz.LINK_GOTO:
    anchor(p,r,mapping.get(l['page'],1))
   elif l['kind']==fitz.LINK_NAMED and str(l.get('page','')).isdigit():anchor(p,r,mapping[int(l['page'])-1])
   elif l['kind']==fitz.LINK_URI:anchor(p,r,map_uri(l['uri'],oldtree,newtree))
  anchor(p,fitz.Rect(42,918,480,940),REPO+'/commit/'+RUNTIME)
 for index,ch,title in new_page_map:
  anchor(out[index],fitz.Rect(518,62,642,90),1)
  anchor(out[index],fitz.Rect(42,918,480,940),REPO+'/commit/'+RUNTIME)
 toc=[[1,'Contents',2]]
 # Use original subheadings and current new topics as a single index.
 old_bookmarks={x[2]-1:x[1] for x in old.get_toc() if x[2]>2 and x[0]>=2}
 added_by_idx={a:t for a,_,t in new_page_map}
 for ch,(a,b) in enumerate(ranges):
  toc.append([1,CHAPTERS[ch],a+1])
  for index in range(a,b+1):
   if index in added_by_idx:title=added_by_idx[index]
   else:
    n=next(n for n,i in ordered if i==index)
    title=old_bookmarks.get(n-1) or old[n-1].get_text().splitlines()[5]
   toc.append([2,title,index+1])
 out.set_toc(toc);out.set_metadata({'title':'Confluxor V1 Engineering Manual','author':'Confluxor','subject':'Unified technical reference, 27 December 2026','creationDate':'D:20261227000000Z','modDate':'D:20261227000000Z'})
 out.save(output,garbage=4,deflate=True,no_new_id=True)
 # Internal audit artifact only, not incorporated into reader-facing PDF.
 with open(register,'w',newline='') as file:
  w=csv.writer(file,lineterminator='\n');w.writerow(['source_page','final_page','chapter','edited_passages','changed_linked_files','added_topics'])
  for n,index in ordered:
   ch=next(i for i in range(16) if STARTS[i]<=n<STARTS[i+1])
   files=set()
   for l in original_links[n-1]:
    m=re.match(re.escape(OLD_REPO)+r'/blob/'+OLD_SOURCE+r'/([^#?]+)',l.get('uri',''))
    if m and oldtree.get(m[1])!=newtree.get(m[1]):files.add(m[1])
   w.writerow([n,index+1,CHAPTERS[ch],len(amendments.get(str(n),[])),' | '.join(sorted(files)),' | '.join(x['title'] for x in additions.get(str(n),[]))])
 print(f'{total} pages; {len(ordered)} detailed body pages; {sum(map(len,amendments.values()))} inline edits; {len(new_page_map)} new technical topics; {len(toc)} bookmarks')
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--output',type=Path,required=True);p.add_argument('--register',type=Path,required=True);p.add_argument('--font-dir',type=Path,default=Path('/usr/share/fonts/truetype/artifacts'));args=p.parse_args();main(args.output,args.register,args.font_dir)
