from pathlib import Path
import sys
import shutil
import xml.etree.ElementTree as ET
base=Path(sys.argv[1])
out=Path(sys.argv[2])
shutil.copyfile(base/'Assets'/'icon.png',out/'logo.png')
x='http://schemas.microsoft.com/winfx/2006/xaml'
ui='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
ET.register_namespace('',ui)
ET.register_namespace('x',x)
def local(s): return s.split('}')[-1]
def path(name): return base/(name+'.xaml')
def flatten(name):
 root=ET.parse(path(name)).getroot()
 for node in list(root.iter()):
  if node.get('Source')=='ms-appx:///Assets/icon.png': node.set('{'+x+'}Name','PreviewLogo')
  for k,v in list(node.attrib.items()):
   key=local(k)
   if key in ['Class','Ignorable','NavigationCacheMode','SizeChanged','Loaded','Unloaded','Click','Tapped','KeyDown','TextChanged','PointerEntered','PointerExited','PointerCaptureLost','RightTapped','SelectionChanged','QuerySubmitted','LostFocus','SuggestionChosen','FieldModifier','Opening'] or v.startswith('{x:Bind') or 'ms-appx:' in v or key=='UriSource' or key.startswith('Design'):
    del node.attrib[k]
  for child in list(node):
   typ=local(child.tag)
   if typ=='PlaylistEntry':
    entry=flatten('Controls/PlaylistEntry')
    node.insert(list(node).index(child),entry[0])
    node.remove(child)
   elif typ=='InfoBar':
    node.remove(child)
 return root
def export(root,name):
 root.set('Background','{ThemeResource ApplicationPageBackgroundThemeBrush}')
 for child in root.iter():
  if child.get('{'+x+'}Name')=='TbHelloUserName': child.set('Text','登录后可查看推荐和喜欢的音乐')
  if child.get('{'+x+'}Name')=='RankStatus': child.set('Text','正在加载…')
  if child.get('{'+x+'}Name')=='Address': child.set('Text','3778678')
 f=out/(name+'.xaml')
 ET.ElementTree(root).write(f,encoding='utf-8',xml_declaration=False)
 print(name,f.stat().st_size)
export(flatten('Pages/Welcome'),'welcome')
export(flatten('Pages/Home'),'home')
layout=flatten('Pages/LocalMusicPage')
for node in layout.iter():
 for child in list(node):
  tag=local(child.tag)
  if tag in ['ListView.ItemTemplate', 'ProgressRing']: node.remove(child)
  if tag=='ListView': child.attrib.pop('ItemClick',None)
  if tag=='Pivot': child.set('SelectedIndex','1')
  if tag=='TextBlock' and child.get('Style')=='{StaticResource BodyTextBlockStyle}':
   child.set('Text','已加载 5000 首，跳过 10 个文件')
   child.set('{'+x+'}Name','Status')
export(layout,'local')
