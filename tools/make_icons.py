from pathlib import Path
from PIL import Image, ImageDraw
p=Path('assets')
svg='''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128"><rect width="128" height="128" rx="32" fill="#173E32"/><g fill="none" stroke="#BFF4CF" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"><path d="M31 55v18M46 43v42M61 32v64M78 64h21m-10-10 10 10-10 10"/></g></svg>'''
(p/'logo.svg').write_text(svg,encoding='utf-8')
s=4;im=Image.new('RGBA',(128*s,128*s));d=ImageDraw.Draw(im);d.rounded_rectangle((0,0,128*s-1,128*s-1),radius=32*s,fill='#173E32')
for points in [[(31,55),(31,73)],[(46,43),(46,85)],[(61,32),(61,96)],[(78,64),(99,64)],[(89,54),(99,64),(89,74)]]:
 pts=[(x*s,y*s) for x,y in points];d.line(pts,fill='#BFF4CF',width=9*s,joint='curve')
 for x,y in pts:d.ellipse((x-4.5*s,y-4.5*s,x+4.5*s,y+4.5*s),fill='#BFF4CF')
im.resize((256,256),Image.Resampling.LANCZOS).save(p/'app.png')
im.resize((256,256),Image.Resampling.LANCZOS).save(p/'app.ico',sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])
Path('android/res/drawable/app_icon.xml').write_text('''<vector xmlns:android="http://schemas.android.com/apk/res/android" android:width="128dp" android:height="128dp" android:viewportWidth="128" android:viewportHeight="128"><path android:fillColor="#173E32" android:pathData="M32,0 L96,0 Q128,0 128,32 L128,96 Q128,128 96,128 L32,128 Q0,128 0,96 L0,32 Q0,0 32,0"/><path android:fillColor="@android:color/transparent" android:strokeColor="#BFF4CF" android:strokeWidth="9" android:strokeLineCap="round" android:strokeLineJoin="round" android:pathData="M31,55 L31,73 M46,43 L46,85 M61,32 L61,96 M78,64 L99,64 M89,54 L99,64 L89,74"/></vector>''')
Path('android/res/drawable/app_foreground.xml').write_text('''<vector xmlns:android="http://schemas.android.com/apk/res/android" android:width="108dp" android:height="108dp" android:viewportWidth="160" android:viewportHeight="160"><path android:fillColor="@android:color/transparent" android:strokeColor="#BFF4CF" android:strokeWidth="9" android:strokeLineCap="round" android:strokeLineJoin="round" android:pathData="M47,71 L47,89 M62,59 L62,101 M77,48 L77,112 M94,80 L115,80 M105,70 L115,80 L105,90"/></vector>''')
Path('android/res/drawable/notification_icon.xml').write_text('''<vector xmlns:android="http://schemas.android.com/apk/res/android" android:width="24dp" android:height="24dp" android:viewportWidth="128" android:viewportHeight="128"><path android:fillColor="@android:color/transparent" android:strokeColor="#FFFFFF" android:strokeWidth="10" android:strokeLineCap="round" android:strokeLineJoin="round" android:pathData="M20,49 L20,79 M40,32 L40,96 M60,17 L60,111 M83,64 L111,64 M96,49 L111,64 L96,79"/></vector>''')
Path('android/res/values/colors.xml').write_text('<resources><color name="icon_background">#173E32</color></resources>')
Path('android/res/mipmap-anydpi-v26/ic_launcher.xml').write_text('''<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android"><background android:drawable="@color/icon_background"/><foreground android:drawable="@drawable/app_foreground"/><monochrome android:drawable="@drawable/app_foreground"/></adaptive-icon>''')
