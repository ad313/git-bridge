"""P1 laboratory only. Run with Python 3.12 + cryptography + Git. Never open external files."""
import csv, hashlib, io, json, os, random, shutil, statistics, struct, subprocess, tempfile, time, uuid, zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from cryptography.hazmat.primitives.asymmetric import rsa, padding
from cryptography.hazmat.primitives import hashes

assert __debug__, 'Run without -O'
ENV = {k:v for k,v in os.environ.items() if not k.upper().startswith('GIT_')}
ENV.update(GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT='0',
           GIT_AUTHOR_NAME='Lab', GIT_COMMITTER_NAME='Lab', GIT_AUTHOR_EMAIL='lab@example.invalid',
           GIT_COMMITTER_EMAIL='lab@example.invalid', GIT_DEFAULT_HASH='sha1')
GIT=Path(shutil.which('git')).parent.parent/'mingw64/bin/git.exe'
if not GIT.exists(): GIT='git'
VERSION = subprocess.check_output(['git','--version'], text=True).strip()
def git(repo,*args,data=None):
    cmd=[GIT,'-c','core.autocrlf=false','-c','gc.auto=0','-c','pack.threads=1','-c','pack.compression=6',*args]
    p=subprocess.run(cmd,cwd=repo,input=data,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env=ENV)
    if p.returncode:
        raise RuntimeError((args,p.stderr.decode(errors='replace')))
    return p.stdout.decode().strip()

def init(repo,bare=False):
    repo.mkdir()
    git(repo,'init','-q','-b','main','--template=',*(['--bare'] if bare else []))
    return repo

def commit(repo,name,content):
    if os.getenv('GB4_OBJECT_CONTROL')=='yes' and name.endswith('.txt'):
        h=git(repo,'hash-object','-w','--stdin',data=content)
        git(repo,'update-index','--add','--cacheinfo','100644',h,name)
        git(repo,'checkout-index','-f','--',name)
        git(repo,'commit','-qm',name)
        assert int(git(repo,'cat-file','-s','HEAD:'+name))==len(content)
        return git(repo,'rev-parse','HEAD')
    (repo/name).write_bytes(content)
    git(repo,'add','--',name)
    git(repo,'commit','-qm',name)
    return git(repo,'rev-parse','HEAD')

def oid():
    return str(uuid.uuid4())

def reachable(repo,heads):
    if not heads: return set()
    return set(git(repo,'rev-list','--objects','--no-object-names',*heads).split())

def audit(repo,raw,tips,bases):
    # A thin pack may need local objects appended by index-pack. Count wire entries only.
    header,pack=raw.split(b'\n\n',1)
    required=[s[1:41] for s in header.decode().splitlines() if s.startswith('-')]
    n=struct.unpack('>I',pack[8:12])[0]
    digest=git(repo,'index-pack','--stdin','--fix-thin',data=pack).split()[-1]
    idx=repo/'.git/objects/pack'/('pack-'+digest+'.idx')
    lines=git(repo,'verify-pack','-v',str(idx)).splitlines()
    entries=sorted((int(s[4]),s[0]) for s in map(str.split,lines) if len(s)>=5 and len(s[0])==40)
    expected=reachable(repo,tips)-reachable(repo,bases)
    assert len(expected)==n and {v for _,v in entries[:n]}==expected
    return required,n,len(entries)-n

class Peer:
    def __init__(self,root,name):
        self.root=root/name
        self.root.mkdir()
        self.name=name
        self.key=rsa.generate_private_key(public_exponent=65537,key_size=2048)
        self.seq=0
        self.gen=1
        self.remote_gen=0
        self.watermark={}
        self.known={}
        self.sent={}
        self.seen={}
        self.claim={}
        self.pending=[]
        self.applied={}
        self.results=set()
        self.repos={p:init(self.root/p) for p in ('x','y')}
        self.approved={'x':['main'],'y':['main']}
        for d in ('in','out','stage'): (self.root/d).mkdir()

    def advertise(self,p):
        repo=self.repos[p]
        tips=git(repo,'for-each-ref','--format=%(objectname)',*['refs/heads/'+h for h in self.approved[p]]).split()
        self.claim[p]=git(repo,'rev-list','--max-count=16',*tips).split() if tips else []

    def build(self,projects,full=False,control=False):
        self.seq+=1
        m=dict(schema=1,pair=self.pair,package=oid(),seq=self.seq,generation=self.gen,
               sender=self.name,to=self.other,format='sha1',items=[],messages=self.pending.copy(),
               have=self.claim.copy(),created=int(time.time()))
        parts={}
        audit_rows=[]
        for p in projects:
            repo=self.repos[p]
            refs=['refs/heads/'+h for h in self.approved[p]]
            tips=dict(zip(refs,git(repo,'rev-parse',*refs).split()))
            history=set(git(repo,'rev-list',*refs).split())
            bases=[] if full else [b for b in self.known.get(p,[]) if b in history]
            if bases: bases=git(repo,'merge-base','--independent',*bases).split()
            if set(tips.values())<=set(bases): continue
            path=self.root/'stage'/oid()
            git(repo,'bundle','create',str(path),*refs,*['^'+b for b in bases])
            raw=path.read_bytes()
            required,n,extra=audit(repo,raw,tips.values(),bases)
            item=dict(project=p,id=oid(),tips=tips,bases=bases,required=required,
                      length=len(raw),sha256=hashlib.sha256(raw).hexdigest())
            m['items'].append(item)
            parts['data/'+item['id']+'.bundle']=raw
            audit_rows.append(dict(project=p,tips=tips,bases=bases,required=required,objects=n,localFixups=extra))
        if not (parts or control or m['messages']): return None,m,[],0
        body=json.dumps(m,separators=(',',':')).encode()
        path=self.root/'stage'/(m['package']+'.gbx')
        with zipfile.ZipFile(path,'w') as z:
            z.writestr('manifest.json',body,zipfile.ZIP_DEFLATED)
            z.writestr('manifest.sig',self.key.sign(body,padding.PKCS1v15(),hashes.SHA256()))
            for k,v in parts.items(): z.writestr(k,v)
        return path,m,audit_rows,sum(map(len,parts.values()))

    def read(self,path):
        with zipfile.ZipFile(path) as z:
            body=z.read('manifest.json')
            self.pub.verify(z.read('manifest.sig'),body,padding.PKCS1v15(),hashes.SHA256())
            m=json.loads(body)
            assert (m['pair'],m['to'],m['sender'],m['format'])==(self.pair,self.name,self.other,'sha1')
            pid=m['package']
            if m['generation']<self.remote_gen: return 'old-generation'
            if pid in self.seen:
                for ack in self.seen[pid]:
                    if ack not in self.pending: self.pending.append(ack)
                return 'duplicate'
            if m['generation']>self.remote_gen:
                self.known.clear()
                self.watermark.clear()
                self.hold_seq={}
                self.remote_gen=m['generation']
            items=[i for i in m['items'] if m['seq']>self.watermark.get(i['project'],0)]
            if not items and m['items']: return 'old-sequence'
            for p,values in m['have'].items():
                if m['seq']>self.hold_seq.get(p,0):
                    self.known[p]=values
                    self.hold_seq[p]=m['seq']
            for msg in m['messages']:
                k=(msg['package'],msg['item'])
                assert self.sent[k]==msg['tips']
                self.results.add((k,msg['status']))
            self.seen[pid]=[]
            status=[]
            for item in items:
                p=item['project']
                self.watermark[p]=m['seq']
                repo=self.repos[p]
                raw=z.read('data/'+item['id']+'.bundle')
                assert hashlib.sha256(raw).hexdigest()==item['sha256']
                f=self.root/'in'/item['id']
                f.write_bytes(raw)
                tips=item['tips']
                if m['seq']>=self.hold_seq.get(p,0):
                    self.known[p]=list(tips.values())
                    self.hold_seq[p]=m['seq']
                ack=dict(package=pid,item=item['id'],tips=tips,status='received',project=p)
                local=set(git(repo,'rev-list','--all').split())
                if not set(item['required'])<=local:
                    try: git(repo,'bundle','verify',str(f))
                    except RuntimeError: pass
                    else: raise AssertionError('expected missing base')
                    ack['status']='missing'
                    self.advertise(p)
                else:
                    git(repo,'bundle','verify',str(f))
                    git(repo,'fetch','-q',str(f),*[r+':refs/lab/'+item['id']+'/'+r.split('/')[-1] for r in tips])
                    head=tips['refs/heads/main']
                    git(repo,'merge','-q','--ff-only',head)
                    assert git(repo,'rev-parse','HEAD')==head
                    git(repo,'fsck','--full','--no-progress')
                    self.applied[p]=head
                    self.claim[p]=list(tips.values())
                status.append(p+'='+ack['status'])
                self.pending.append(ack)
                self.seen[pid].append(ack)
            return ','.join(status) or 'control'
def trial(run):
    rows=[]
    with tempfile.TemporaryDirectory(prefix='gb4lab-') as td:
        root=Path(td)
        d,l=Peer(root,'D'),Peer(root,'L')
        d.pair=l.pair=oid()
        for a,b in ((d,l),(l,d)):
            a.other=b.name
            a.pub=b.key.public_key()
        def send(name,a,projects='',*,control=False,full=False,allow=False,limit=None,reuse=None,drop=False,estimate=False):
            b=l if a is d else d
            start=time.perf_counter()
            parcel=reuse or a.build(projects,full,control)
            file,m,details,size=parcel
            length=file.stat().st_size if file else 0
            ms=round(1000*(time.perf_counter()-start))
            count=elapsed=0
            if not file: result='empty'
            elif estimate: result='comparison'
            elif limit and length>limit: result='budget'
            elif any(not i['bases'] for i in m['items']) and not allow: result='confirm-full'
            else:
                out=a.root/'out'/file.name
                shutil.copyfile(file,out)
                count=1
                if not reuse: a.pending.clear()
                for i in m['items']: a.sent[m['package'],i['id']]=i['tips']
                dest=b.root/'in'/file.name
                shutil.copyfile(out,dest)
                out.unlink()
                if drop:
                    dest.unlink()
                    result='lost'
                else:
                    hidden=root/'disconnected'
                    a.root.rename(hidden)
                    try:
                        start=time.perf_counter()
                        result=b.read(dest)
                        elapsed=round(1000*(time.perf_counter()-start))
                    finally: hidden.rename(a.root)
            assert not list((a.root/'out').iterdir())
            rows.append(dict(run=run,git=VERSION,case=name,direction=a.name+'>'+b.name,package=m['package'],
                             bundle=size,gbx=length,build_ms=ms,read_ms=elapsed,transfers=count,
                             transferred=length*count,result=result,details=json.dumps(details,separators=(',',':'))))
            if run==1: print(name,length,result,flush=True)
            return parcel

        x,y=d.repos.values()
        lx=l.repos['x']
        company=init(root/'company.git',True)
        rng=random.Random(83)
        def text(): return bytes(rng.randrange(65,91) for _ in range(1024))
        A=commit(x,'历史.bin',rng.randbytes(32<<20))
        git(x,'push','-q',str(company),'main')
        git(lx,'fetch','-q',str(company),'main')
        git(lx,'merge','--ff-only','FETCH_HEAD')
        # Existing laptop has a private descendant unknown to D. Only the common ancestor matches.
        git(lx,'switch','-qc','private')
        commit(lx,'local.txt',text())
        l.approved['x']=['private']
        l.advertise('x')
        git(lx,'switch','-q','main')
        l.approved['x']=['main']
        B=commit(x,'下发.txt',text())
        send('unconfirmed',d,'x')
        assert rows[-1]['result']=='confirm-full'
        send('request',l,control=True)
        assert d.known['x'][1]==A
        send('down-full',d,'x',full=True,estimate=True)
        down=send('down',d,'x')
        assert down[1]['items'][0]['bases']==[A] and l.applied['x']==B
        C=commit(lx,'回交.txt',text())
        send('up-full',l,'x',full=True,estimate=True)
        up=send('up',l,'x')
        assert up[1]['items'][0]['bases']==[B] and d.applied['x']==C
        git(x,'push','-q',str(company),'main')
        assert git(company,'rev-parse','main')==C
        d.pending[0]['status']='pushed'
        result=send('receipt',d)
        assert len(l.results)==1 and not l.pending
        for j in (1,2):
            send('idle'+str(j),d,'x')
            send('silent'+str(j),l,'x')
            assert all(r['gbx']==0 for r in rows[-2:])
        if os.getenv('GB4_OBJECT_CONTROL')=='yes':
            sizes={r['case']:r['gbx'] for r in rows}
            for name in ('up','down'): assert sizes[name]*100<sizes[name+'-full']
            assert sizes['receipt']<=16384
            assert sum(sizes[k] for k in ('down','up','receipt','request'))<524288
            return rows
        send('repeat-result',d,reuse=result)
        assert len(l.results)==1
        # Replace laptop cache with the pre-B snapshot, preserving no B objects.
        old=lx.with_name('old')
        lx.rename(old)
        init(lx)
        git(lx,'fetch','-q',str(old),A)
        git(lx,'merge','--ff-only','FETCH_HEAD')
        l.claim.clear()
        l.applied.clear()
        commit(y,'项目二.txt',text())
        D=commit(x,'更新.txt',text())
        failed=send('partial',d,'xy',allow=True)
        assert rows[-1]['result']=='x=missing,y=received'
        l.gen+=1
        send('missing',l,control=True)
        assert d.known['x']==[A]
        repair=send('repair',d,'xy')
        assert [i['project'] for i in repair[1]['items']]==['x'] and l.applied['x']==D
        send('stale-generation',l,reuse=up)
        assert rows[-1]['result']=='old-generation' and d.known['x']==[A]
        lost=send('lost-receipt',l,drop=True)
        assert d.known['x']==[A]
        send('resend-status',l,reuse=lost)
        assert d.known['x']==[D], (d.known, lost[1])
        send('duplicate',d,reuse=repair)
        assert rows[-1]['result']=='duplicate'
        send('duplicate-ack',l)
        commit(x,'one.txt',text())
        late=send('lost-data',d,'x',drop=True)
        E=commit(x,'two.txt',text())
        send('catchup',d,'x')
        send('late',d,reuse=late)
        assert rows[-1]['result']=='old-sequence' and l.applied['x']==E
        send('ack',l)
        commit(y,'late.txt',text())
        delayed=send('delay-y',d,'y',drop=True)
        commit(x,'early.txt',text())
        send('early-x',d,'x')
        send('late-y',d,reuse=delayed)
        assert rows[-1]['result']=='y=received'
        send('joint-ack',l)
        git(x,'switch','-qc','side')
        commit(x,'分支.txt',text())
        git(x,'switch','-q','main')
        commit(x,'主线.txt',text())
        d.approved['x'].append('side')
        send('forks',d,'x')
        send('fork-ack',l)
        git(x,'merge','-q','--no-ff','side','-m','merge')
        d.approved['x']=['main']
        merged=send('merge',d,'x')
        assert len(merged[1]['items'][0]['bases'])==2
        send('merge-ack',l)
        for j in range(8): commit(x,'连续.txt',text())
        commit(y,'第二.txt',text())
        send('multi',d,'xy')
        assert rows[-1]['result']=='x=received,y=received'
        send('multi-ack',l)
        commit(x,'large.dat',rng.randbytes(4<<20))
        send('over-budget',d,'x',limit=512<<10)
        assert rows[-1]['result']=='budget'
        send('large',d,'x')
        send('large-ack',l)
        for j in (1,2):
            buf=io.BytesIO()
            with zipfile.ZipFile(buf,'w',zipfile.ZIP_DEFLATED) as z:
                z.writestr('data',rng.randbytes(2<<20))
            commit(x,'archive.zip',buf.getvalue())
            send('zip'+str(j),d,'x')
            send('zip-ack'+str(j),l)
        git(x,'switch','--orphan','rewrite')
        commit(x,'new.txt',text())
        git(x,'branch','-M','main')
        send('rewrite',d,'x')
        assert rows[-1]['result']=='confirm-full'
        l.gen+=1
        l.claim={'x':[],'y':[]}
        send('revoke',l,control=True)
        assert not d.known['x'] and not d.known['y']
        sizes={r['case']:r['gbx'] for r in rows}
        for name in ('up','down'): assert sizes[name]*100<sizes[name+'-full']
        assert sizes['receipt']<=16384
        assert sum(sizes[k] for k in ('down','up','receipt','request'))<524288
    assert not root.exists()
    return rows

if __name__=='__main__':
    import sys
    target=Path(sys.argv[1])
    if target.exists(): raise FileExistsError(target)
    with ThreadPoolExecutor(max_workers=3) as pool:
        runs=list(pool.map(trial,range(1,4)))
    target.mkdir()
    with (target/'raw.csv').open('w',newline='',encoding='utf-8-sig') as f:
        w=csv.DictWriter(f,fieldnames=list(runs[0][0]))
        w.writeheader()
        for rows in runs: w.writerows(rows)
    with (target/'summary.csv').open('w',newline='',encoding='utf-8-sig') as f:
        w=csv.writer(f)
        w.writerow(['case','median_bytes','max_bytes','median_build_ms','median_read_ms','median_transferred','result'])
        for group in zip(*runs,strict=True):
            assert len({(r['case'],r['result']) for r in group})==1
            med=lambda key:statistics.median(r[key] for r in group)
            w.writerow([group[0]['case'],med('gbx'),max(r['gbx'] for r in group),med('build_ms'),med('read_ms'),med('transferred'),group[0]['result']])
    print('PASS',len(runs[0]),'cases x 3')

