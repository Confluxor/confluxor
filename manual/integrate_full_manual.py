"""Integrate all 200 original reference pages with chapter-specific current updates.

The original PDF and original source tree are read from pinned Git objects. The
reference pages are embedded as vector PDF pages, without rewriting their
technical body, and every original link is mapped to the new page or canonical
repository. A visible correction/source-delta strip makes the historical scope
explicit. The CSV is a per-page traceability record, not semantic certification.
"""
import csv
import json
import re
import subprocess
from pathlib import Path
from urllib.parse import unquote

import fitz

ROOT = Path(__file__).resolve().parent.parent
MANUAL = ROOT / "manual"
ORIGINAL_PDF_COMMIT = "70b28885ca826b2e71130e7398d1fddde59f152f"
ORIGINAL_SOURCE = "a9815508ad08735e97e9e0b3edda28052519065a"
CURRENT_SOURCE = "988eb6bf30c500a0aec27a0c827656c232405117"
REPO = "https://github.com/Confluxor/confluxor"
OLD_REPO = "https://github.com/mmeshref/confluxor"
ORIGINAL_PATH = "manual/Confluxor-V1-Engineering-Manual.pdf"
STARTS = [3,11,24,32,46,59,72,82,89,95,113,137,145,150,165,180,201]
WIDTH = 680
BAND = 114
HEIGHT = 956+BAND
NAVY=(.07,.15,.23)
TEAL=(.00,.45,.48)
GRAY=(.26,.35,.43)
PALE=(.91,.96,.97)
AMBER=(.97,.94,.86)
WHITE=(1,1,1)

def git(*args):
    return subprocess.check_output(["git","-C",str(ROOT),*args])

def tree(ref):
    out = {}
    for line in git("ls-tree","-r",ref).decode().splitlines():
        meta,path=line.split("\t",1);out[path]=meta.split()[2]
    return out

def linked_sources(page):
    pat=re.compile(re.escape(OLD_REPO)+r"/(?:blob|tree)/"+ORIGINAL_SOURCE+r"/([^#?]+)")
    return sorted({unquote(m[1]) for link in page.get_links() if (m:=pat.match(link.get("uri","")))})

def original_title(page):
    t=page.get_text().splitlines()
    return ("Original cover" if page.number==0 else "Original contents" if page.number==1 else t[5])

def correction(page_num, corrections):
    for span,note in corrections.items():
        a,_,b=span.partition("-")
        if int(a)<=page_num<=int(b or a):return note
    raise ValueError(f"No correction context for original page {page_num}")

def text(page, x, y, s, size=10, color=NAVY, bold=False):
    page.insert_text((x,y),s,fontsize=size,fontname="hebo" if bold else "helv",color=color)

def box(page, rect, s, size=9, color=GRAY, bold=False):
    result=page.insert_textbox(rect,s,fontsize=size,fontname="hebo" if bold else "helv",color=color,lineheight=1.15)
    if result<-.01:raise ValueError(f"Text overflow on page {page.number+1}: {s[:90]}")
    return result

def link(page,rect,target):
    if isinstance(target,int):page.insert_link({"kind":fitz.LINK_GOTO,"from":rect,"page":target,"to":fitz.Point(0,0)})
    else:page.insert_link({"kind":fitz.LINK_URI,"from":rect,"uri":target})

def transform(rect,src_rect,dst_rect):
    sx,sy=dst_rect.width/src_rect.width,dst_rect.height/src_rect.height
    return fitz.Rect(dst_rect.x0+(rect.x0-src_rect.x0)*sx,dst_rect.y0+(rect.y0-src_rect.y0)*sy,
                     dst_rect.x0+(rect.x1-src_rect.x0)*sx,dst_rect.y0+(rect.y1-src_rect.y0)*sy)

def assemble(current_pdf,output,register):
    original=fitz.open(stream=git("show",f"{ORIGINAL_PDF_COMMIT}:{ORIGINAL_PATH}"),filetype="pdf")
    current=fitz.open(current_pdf)
    if len(original)!=200:raise ValueError("Unexpected source manual page count")
    corrections=json.loads((MANUAL/"engineering-manual-corrections.json").read_text())
    old_tree=tree(ORIGINAL_SOURCE);new_tree=tree(CURRENT_SOURCE)
    chapters=[(title,page-1) for level,title,page in current.get_toc() if level==1 and re.match(r"^\d+\. ",title)]
    if len(chapters)!=16 or len({p for _,p in chapters})!=16:raise ValueError("Current updates need one page start per chapter")
    out=fitz.open()
    # Reserve new cover and consolidated TOC.
    for _ in range(2):out.new_page(width=WIDTH,height=HEIGHT)
    old_map={};cur_map={0:0,1:1};entries=[];records=[];todo_links=[]
    for ch,(title,a) in enumerate(chapters):
        b=chapters[ch+1][1] if ch<15 else len(current)
        first_cur=len(out)
        for i in range(a,b):
            page=out.new_page(width=WIDTH,height=HEIGHT);cur_map[i]=page.number
            page.draw_rect(fitz.Rect(0,0,WIDTH,BAND),color=None,fill=PALE)
            text(page,42,31,"CURRENT TECHNICAL UPDATE",15,TEAL,True)
            box(page,fitz.Rect(42,42,638,67),title,12,NAVY,True)
            text(page,42,87,"27 December 2026 | Current chapter corrections take precedence over retained 15 December detail.",9,GRAY)
            text(page,42,103,"Consolidated contents",9,TEAL,True);link(page,fitz.Rect(38,91,166,108),1)
            rect=fitz.Rect(0,BAND,WIDTH,HEIGHT)
            page.show_pdf_page(rect,current,i,keep_proportion=True)
            sr=current[i].rect;scale=min(rect.width/sr.width,rect.height/sr.height)
            actual=fitz.Rect(rect.x0+(rect.width-sr.width*scale)/2,rect.y0+(rect.height-sr.height*scale)/2,
                rect.x0+(rect.width+sr.width*scale)/2,rect.y0+(rect.height+sr.height*scale)/2)
            todo_links.append(("current",i,page.number,actual))
        first_old=len(out)
        for n in range(STARTS[ch],STARTS[ch+1]):
            page=out.new_page(width=WIDTH,height=HEIGHT);old_map[n-1]=page.number
            orig=original[n-1];sources=linked_sources(orig)
            changed=[p for p in sources if old_tree.get(p)!=new_tree.get(p)]
            removed=[p for p in changed if p not in new_tree]
            absent=[p for p in sources if p not in old_tree]
            if absent:raise ValueError("Historical target missing: "+", ".join(absent))
            note=correction(n,corrections)
            state="changed" if changed else "unchanged" if sources else "no file link"
            page.draw_rect(fitz.Rect(0,0,WIDTH,BAND),color=None,fill=AMBER if changed or note.startswith("SUPERSEDED") else PALE)
            text(page,42,24,f"DETAILED REFERENCE | original page {n:03d} | full page {page.number+1:03d}",11,NAVY,True)
            box(page,fitz.Rect(42,32,638,77),note,9,GRAY)
            msg=f"Pinned 15 Dec source: {len(sources)} linked file(s), {len(changed)} changed, {len(removed)} absent at current baseline."
            text(page,42,88,msg,8.4,GRAY)
            text(page,42,103,"Current chapter update",9,TEAL,True);link(page,fitz.Rect(39,91,164,108),first_cur)
            text(page,181,103,"Consolidated contents",9,TEAL,True);link(page,fitz.Rect(178,91,310,108),1)
            text(page,328,103,"Page/source reconciliation register",9,TEAL,True)
            link(page,fitz.Rect(325,91,525,108),REPO+"/blob/main/manual/engineering-manual-page-reconciliation.csv")
            rect=fitz.Rect(0,BAND,WIDTH,HEIGHT)
            page.show_pdf_page(rect,original,n-1,keep_proportion=False)
            todo_links.append(("original",n-1,page.number,rect))
            records.append(dict(original_page=n,full_page=page.number+1,chapter=title,original_title=original_title(orig),
                                file_links=len(sources),changed_files=len(changed),removed_files=len(removed),source_status=state,
                                source_paths=" | ".join(sources),changed_paths=" | ".join(changed),
                                current_changed_source_links=" | ".join(REPO+"/blob/"+CURRENT_SOURCE+"/"+p for p in changed if p in new_tree),
                                removed_paths=" | ".join(removed),current_update=note))
        entries.append((title,first_cur,len(out)-(STARTS[ch+1]-STARTS[ch])-1,first_old,len(out)-1))
    # Keep original cover and TOC for source provenance and navigation too.
    appendix_start=len(out)
    for i in (0,1):
        page=out.new_page(width=WIDTH,height=HEIGHT);old_map[i]=page.number
        page.draw_rect(fitz.Rect(0,0,WIDTH,BAND),color=None,fill=PALE)
        text(page,42,31,"PRIOR EDITION PROVENANCE | original page "+str(i+1),14,NAVY,True)
        box(page,fitz.Rect(42,43,638,83),correction(i+1,corrections),10,GRAY)
        text(page,42,103,"Consolidated contents",9,TEAL,True);link(page,fitz.Rect(38,91,166,108),1)
        rect=fitz.Rect(0,BAND,WIDTH,HEIGHT);page.show_pdf_page(rect,original,i,keep_proportion=False)
        todo_links.append(("original",i,page.number,rect))
        records.append(dict(original_page=i+1,full_page=page.number+1,chapter="Prior edition provenance",original_title=original_title(original[i]),
            file_links=len(linked_sources(original[i])),changed_files=0,removed_files=0,source_status="provenance",
            source_paths=" | ".join(linked_sources(original[i])),changed_paths="",current_changed_source_links="",removed_paths="",current_update=correction(i+1,corrections)))
    # Map all original and current PDF hyperlinks into the assembled edition.
    link_counts={"original":0,"current":0}
    for kind,i,j,dst in todo_links:
        src=original if kind=="original" else current
        p=out[j]
        for l in src[i].get_links():
            r=transform(l["from"],src[i].rect,dst)
            if l["kind"]==fitz.LINK_URI:
                link(p,r,l["uri"].replace(OLD_REPO,REPO));link_counts[kind]+=1
            elif l["kind"]==fitz.LINK_GOTO:
                target=(old_map if kind=="original" else cur_map)[l["page"]]
                link(p,r,target);link_counts[kind]+=1
            elif l["kind"]==fitz.LINK_NAMED and str(l.get("page","")).isdigit():
                target=int(l["page"])-1
                link(p,r,(old_map if kind=="original" else cur_map)[target]);link_counts[kind]+=1
            else:raise ValueError(f"Unsupported hyperlink: {l}")
    # Front cover.
    p=out[0];p.draw_rect(fitz.Rect(0,0,WIDTH,20),color=None,fill=TEAL)
    text(p,42,80,"CONFLUXOR / V1",14,TEAL,True)
    box(p,fitz.Rect(42,119,638,245),"Engineering manual\nFull technical reference",37,NAVY,True)
    box(p,fitz.Rect(42,260,638,342),"Updated implementation, detailed original contracts, worked API journeys, configuration dictionary and acceptance evidence.",18,GRAY)
    p.draw_rect(fitz.Rect(42,384,638,520),color=None,fill=PALE)
    text(p,57,412,"27 December 2026 | Public pre-release | "+str(len(out))+" pages",14,NAVY,True)
    text(p,57,440,"Current runtime: "+ORIGINAL_PDF_COMMIT,10,GRAY)
    text(p,57,460,"Current documentation: "+CURRENT_SOURCE,10,GRAY)
    text(p,57,480,"Original technical reference: "+ORIGINAL_SOURCE,10,GRAY)
    text(p,57,503,"All 200 prior pages retained; detailed original text and diagrams are searchable.",10,NAVY)
    box(p,fitz.Rect(42,555,638,660),"How to use this edition: each chapter starts with current contracts and amendments, followed by the matching complete detailed reference pages. A visible banner identifies changed linked source and specific superseded claims. Historical examples are not authority or proof of current acceptance.",13,GRAY)
    box(p,fitz.Rect(42,675,638,750),"Active development. Not officially released. Use at your own risk. Verify the actual branch, current contracts, applicable rights and required gates before any external action.",13,NAVY,True)
    text(p,42,804,"Open consolidated contents",14,TEAL,True);link(p,fitz.Rect(38,786,256,814),1)
    # Unified chapter contents with both preceding current update and detailed reference.
    p=out[1];text(p,42,52,"Consolidated contents",26,NAVY,True)
    box(p,fitz.Rect(42,68,638,114),"Select either the updated chapter or its complete original detailed reference. The bookmarks also list original subtopics individually.",11,GRAY)
    p.draw_rect(fitz.Rect(42,120,638,150),color=None,fill=NAVY)
    text(p,50,139,"CHAPTER",10,WHITE,True);text(p,427,139,"CURRENT",9,WHITE,True);text(p,524,139,"DETAILED",9,WHITE,True)
    for i,(title,a,b,c,d) in enumerate(entries):
        y=150+i*43
        if i%2==0:p.draw_rect(fitz.Rect(42,y,638,y+43),color=None,fill=PALE)
        box(p,fitz.Rect(50,y+8,416,y+38),title,11,NAVY,True)
        text(p,427,y+24,f"{a+1}-{b+1}",10,TEAL,True);link(p,fitz.Rect(420,y,519,y+43),a)
        text(p,524,y+24,f"{c+1}-{d+1}",10,TEAL,True);link(p,fitz.Rect(520,y,638,y+43),c)
    text(p,42,865,"Original cover and contents (provenance): "+str(appendix_start+1)+"-"+str(len(out)),11,TEAL,True)
    link(p,fitz.Rect(42,849,600,875),appendix_start)
    text(p,42,901,"Page-specific source delta register (CSV)",11,TEAL,True)
    link(p,fitz.Rect(42,886,410,911),REPO+"/blob/main/manual/engineering-manual-page-reconciliation.csv")
    # Bookmarks: all original detailed headings and new chapter updates.
    toc=[[1,"Consolidated contents",2]]
    old_toc=original.get_toc()
    for ch,(title,a,b,c,d) in enumerate(entries):
        toc.append([1,title,a+1]);toc.append([2,"Current technical update",a+1])
        toc.append([2,"Complete detailed reference (15 Dec source)",c+1])
        for level,sub,num in old_toc:
            if level>=2 and STARTS[ch]<=num<STARTS[ch+1]:toc.append([3,sub,old_map[num-1]+1])
    toc.append([1,"Prior edition cover and contents",appendix_start+1])
    toc.extend([[2,"Original cover",old_map[0]+1],[2,"Original contents",old_map[1]+1]])
    out.set_toc(toc)
    out.set_metadata({"title":"Confluxor V1 Engineering Manual - Full Technical Reference",
                      "author":"Confluxor","subject":"Current updates and all original technical reference pages",
                      "creationDate":"D:20261227000000Z","modDate":"D:20261227000000Z"})
    # Verify preservation directly before writing: body text remains unchanged, all pages included.
    assert len(old_map)==200 and len(set(old_map.values()))==200
    for i,j in old_map.items():
        old_text=" ".join(original[i].get_text().split())
        imported_text=" ".join(out[j].get_text(clip=fitz.Rect(0,BAND,WIDTH,HEIGHT)).split())
        if old_text!=imported_text:raise ValueError(f"Original page text mismatch {i+1}")
    records.sort(key=lambda r:r["original_page"])
    with open(register,"w",encoding="utf-8",newline="") as f:
        writer=csv.DictWriter(f,fieldnames=list(records[0]),lineterminator="\n");writer.writeheader();writer.writerows(records)
    out.save(output,garbage=4,deflate=True,no_new_id=True)
    print(f"Full manual: {len(out)} pages; retained {len(old_map)}/200 pages; mapped links {link_counts}; bookmarks {len(toc)}")
    print(f"Detailed pages with changed linked sources: {sum(r['source_status']=='changed' for r in records)}")
