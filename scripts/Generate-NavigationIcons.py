"""Generate adopted B navigation PNG/ICO resources from canonical SVGs, offline.
Existing generated assets are never overwritten. Use --output with a NEW folder.
"""
from pathlib import Path
import argparse,hashlib,json,shutil,struct,subprocess,xml.etree.ElementTree as ET
try:
    from PIL import Image, __version__ as pillow_version
except ImportError as error:
    raise SystemExit(f'Pillow is required. Run with a Python environment that provides Pillow: {error}')

ROOT=Path(__file__).resolve().parents[1]
ASSETS=ROOT/'assets/branding/navigation'
SIZES=(16,20,24,32,40,48,64,128,256)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def main():
 parser=argparse.ArgumentParser(description=__doc__)
 parser.add_argument('--output',type=Path,default=ASSETS)
 parser.add_argument('--node', default='node', help='Node.js executable (default: node on PATH)')
 parser.add_argument('--node-modules', type=Path, required=True,
                     help='Directory containing the installed sharp package')
 args = parser.parse_args()
 node = shutil.which(args.node)
 if node is None:
  parser.error('Node.js was not found. Put node on PATH or pass --node with its executable path.')
 modules = args.node_modules.resolve()
 if not (modules / 'sharp' / 'package.json').is_file():
  parser.error(f'sharp was not found in {modules}. Pass --node-modules with the directory containing sharp.')
 check = subprocess.run([node, '-e', 'require(process.argv[1])', str(modules / 'sharp')],
                        capture_output=True, text=True)
 if check.returncode != 0:
  parser.error(f'Node.js could not load sharp from {modules}. Check the package and its native dependencies:\n{check.stderr.strip()}')
 dest = args.output.resolve()
 if dest!=ASSETS.resolve():
  assert not dest.exists(),'Output folder must be new.'
  dest.mkdir(parents=True)
  for p in ASSETS.glob('nav-*.svg'):shutil.copy2(p,dest/p.name)
 assert not (dest/'png').exists() and not list(dest.glob('*.ico')),'Generated files already exist; use a new output folder.'
 (dest/'png').mkdir();jobs=[];svg_files=sorted(dest.glob('nav-*.svg'));assert len(svg_files)==4
 for svg in svg_files:
  tree=ET.fromstring(svg.read_text());assert tree.attrib['viewBox']=='0 0 64 64'
  assert all(e.tag.split('}')[-1] in {'svg','rect','path'} for e in tree.iter())
  assert all('url(' not in v.lower() and '://' not in v and 'href' not in k for e in tree.iter() for k,v in e.attrib.items())
  for size in SIZES:jobs.append({'input':str(svg),'output':str(dest/f'png/{svg.stem}-{size}.png'),'size':size})
 renderer=ROOT/'scripts/Render-NavigationIcons.cjs'
 run=subprocess.run([node,str(renderer),str(modules)],input=json.dumps(jobs),capture_output=True,text=True)
 if run.returncode != 0:
  parser.exit(1, f'Navigation icon rendering failed: {run.stderr.strip()}\n')
 versions=json.loads(run.stdout);versions.update({'pillow':pillow_version,'sizes':SIZES,'supersampling':4,'downsample':'Lanczos3','previous_reflection':'Applied losslessly after downsampling, equivalent to canonical SVG transform.','generator_sha256':sha(Path(__file__)),'renderer_sha256':sha(renderer)})
 (dest/'tool-versions.json').write_text(json.dumps(versions,indent=2),encoding='utf-8')
 results=[]
 for svg in svg_files:
  frames=[]
  for size in SIZES:
   p=dest/f'png/{svg.stem}-{size}.png';im=Image.open(p)
   assert im.size==(size,size) and im.mode=='RGBA';assert im.getpixel((0,0))[3]==0
   frames.append(p.read_bytes())
  offset=6+16*len(frames);entries=[]
  for size,data in zip(SIZES,frames):
   entries.append(struct.pack('<BBBBHHII',size%256,size%256,0,0,1,32,len(data),offset));offset+=len(data)
  ico=dest/f'{svg.stem}.ico';ico.write_bytes(struct.pack('<HHH',0,1,len(frames))+b''.join(entries)+b''.join(frames))
  image=Image.open(ico);assert image.ico.sizes()=={(s,s) for s in SIZES}
  for size in SIZES:
   assert image.ico.getimage((size,size)).convert('RGBA').tobytes()==Image.open(dest/f'png/{svg.stem}-{size}.png').convert('RGBA').tobytes()
  results.append({'file':ico.name,'sha256':sha(ico),'frames':SIZES})
 for ch in ['stable','dev']:
  for size in SIZES:
   prev=Image.open(dest/f'png/nav-{ch}-prev-{size}.png').convert('RGBA');nxt=Image.open(dest/f'png/nav-{ch}-next-{size}.png').convert('RGBA')
   assert prev.tobytes()==nxt.transpose(Image.Transpose.FLIP_LEFT_RIGHT).tobytes()
 for op in ['prev','next']:
  for size in SIZES:
   a=Image.open(dest/f'png/nav-stable-{op}-{size}.png').getchannel('A');b=Image.open(dest/f'png/nav-dev-{op}-{size}.png').getchannel('A');assert a.tobytes()==b.tobytes()
 files=[p for p in sorted(dest.rglob('*')) if p.is_file() and p.name!='SHA256SUMS.txt']
 (dest/'SHA256SUMS.txt').write_text(''.join(sha(p)+'  '+p.relative_to(dest).as_posix()+'\n' for p in files),encoding='utf-8')
 print(json.dumps({'icons':results,'PNG':len(jobs),'mirror':'all pixels exact','channel_alpha':'exact'},indent=2))
if __name__=='__main__':main()
