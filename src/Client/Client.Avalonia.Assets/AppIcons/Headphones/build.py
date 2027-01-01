"""Build the FlowRate application icons: headphones with sound bars between the ear cups.

With --winter it builds the winter kit instead, into ../HeadphonesWinter: a snowflake in place of the bars, and
no wordmark images. CI puts it over this kit for a winter build.
"""
from math import cos, radians, sin
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
import cairo
import gi
from PIL import Image

gi.require_version('Rsvg', '2.0')
from gi.repository import Rsvg

WINTER = '--winter' in sys.argv[1:]
HERE = Path(__file__).resolve().parent
ROOT = HERE.parent / 'HeadphonesWinter' if WINTER else HERE
SVG = ROOT / 'svg'
PNG = ROOT / 'png'
ANDROID = ROOT / 'Android'
for folder in (SVG, PNG, *(ANDROID / name for name in ('drawable', 'values', 'mipmap-anydpi-v26', 'mipmap-anydpi-v33'))):
    folder.mkdir(parents=True, exist_ok=True)

PURPLE = '#6C63FF'
DARK = '#232323'
COLORS = {'purple': PURPLE, 'white': '#FFFFFF', 'dark': DARK}
# From this size down the compact drawing is used
SMALL = 32


# A drawing is a list of shapes, (path, stroke width); a filled shape has no width. Every format is made from it.
def pill(x, y, width, height, radius):
    right, bottom = x + width, y + height
    arc = lambda to_x, to_y: f'A{radius:g} {radius:g} 0 0 1 {to_x:g} {to_y:g}'
    return (f'M{x + radius:g} {y:g}H{right - radius:g}{arc(right, y + radius)}V{bottom - radius:g}{arc(right - radius, bottom)}'
            f'H{x + radius:g}{arc(x, bottom - radius)}V{y + radius:g}{arc(x + radius, y)}Z', None)


def snowflake(x, y, arm, fork, branch, width):
    """Six arms with a pair of branches each; the branches leave the arm at fork."""
    shapes = []
    for angle in range(0, 360, 60):
        turn = lambda dx, dy: (f'{x + dx * cos(radians(angle)) - dy * sin(radians(angle)):.2f} '
                               f'{y + dx * sin(radians(angle)) + dy * cos(radians(angle)):.2f}')
        shapes.append((f'M{turn(0, 0)}L{turn(0, -arm)}M{turn(-branch, -fork - branch)}L{turn(0, -fork)}'
                       f'L{turn(branch, -fork - branch)}', width))
    return shapes


MARK = [('M116 290V250C116 166 178 106 256 106S396 166 396 250V290', 34), pill(84, 262, 68, 138, 32), pill(360, 262, 68, 138, 32)]
MARK += snowflake(256, 316, 80, 48, 23, 20) if WINTER else [pill(190, 286, 30, 64, 15), pill(241, 252, 30, 132, 15), pill(292, 272, 30, 92, 15)]
# The same on a 32 px grid for small sizes: thicker, with two bars
COMPACT = [('M5 18V14.5C5 8 9.8 3.5 16 3.5S27 8 27 14.5V18', 3), pill(2.5, 16, 6, 12, 2.6), pill(23.5, 16, 6, 12, 2.6)]
COMPACT += snowflake(16, 20, 6, 3.6, 1.8, 1.8) if WINTER else [pill(12, 17, 3, 9, 1.5), pill(17, 14, 3, 14, 1.5)]


def svg(shapes, color):
    return ''.join(f'<path d="{path}" fill="none" stroke="{color}" stroke-width="{width}" stroke-linecap="round" stroke-linejoin="round"/>'
                   if width else f'<path d="{path}" fill="{color}"/>' for path, width in shapes)


def vector(shapes):
    return ''.join(f'''        <path android:fillColor="#00000000" android:strokeColor="#FFFFFFFF" android:strokeWidth="{width}" android:strokeLineCap="round"
            android:strokeLineJoin="round" android:pathData="{path}"/>
''' if width else f'        <path android:fillColor="#FFFFFFFF" android:pathData="{path}"/>\n' for path, width in shapes)


def axaml(shapes):
    brush = '{DynamicResource FlowRateLogoAccentBrush}'
    return ''.join(f'''                <GeometryDrawing Geometry="{path}">
                    <GeometryDrawing.Pen>
                        <Pen Brush="{brush}" Thickness="{width}" LineCap="Round" LineJoin="Round"/>
                    </GeometryDrawing.Pen>
                </GeometryDrawing>
''' if width else f'                <GeometryDrawing Brush="{brush}" Geometry="{path}"/>\n' for path, width in shapes)


def save(name, body, width=512, height=512, title='FlowRate', folder=SVG):
    path = folder / f'{name}.svg'
    path.write_text(f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}" '
                    f'role="img" aria-label="{title}"><title>{title}</title>{body}</svg>\n', encoding='utf-8')
    ET.parse(path)
    return path


def render(path, width, height=None, target=None):
    surface = cairo.ImageSurface(cairo.FORMAT_ARGB32, width, height or width)
    viewport = Rsvg.Rectangle()
    viewport.x, viewport.y, viewport.width, viewport.height = 0, 0, width, height or width
    Rsvg.Handle.new_from_file(str(path)).render_document(cairo.Context(surface), viewport)
    target = target or PNG / f'{path.stem}-{width}.png'
    surface.write_to_png(str(target))
    return target


def ico(target, name, sizes):
    frames = [Image.open(PNG / f'{name}-{size}.png').convert('RGBA') for size in sizes]
    frames[-1].save(target, sizes=[frame.size for frame in frames], append_images=frames[:-1])
    assert Image.open(target).ico.sizes() == {(size, size) for size in sizes}


app = save('app-icon', f'<rect width="512" height="512" rx="112" fill="{PURPLE}"/>{svg(MARK, "#FFFFFF")}', title='FlowRate app icon')
square = save('app-icon-square', f'<rect width="512" height="512" fill="{PURPLE}"/>{svg(MARK, "#FFFFFF")}', title='FlowRate square app icon')
favicon = save('favicon', f'<rect width="32" height="32" rx="7" fill="{PURPLE}"/><g transform="translate(2 2) scale(.875)">{svg(COMPACT, "#FFFFFF")}</g>', 32, 32, 'FlowRate favicon')
for size in (16, 24, 32, 48, 64, 128, 256, 512, 1024):
    render(favicon if size <= SMALL else app, size, target=PNG / f'app-icon-{size}.png')
render(square, 1024)
for size in (16, 32, 48):
    render(favicon, size)
for name, color in COLORS.items():
    mark = save(f'mark-{name}', svg(MARK, color), title='FlowRate headphones mark')
    for size in (64, 128, 256, 512):
        render(mark, size)
    tray = save(f'tray-{name}', svg(COMPACT, color), 32, 32, 'FlowRate tray icon')
    for size in (16, 20, 24, 32, 48):
        render(tray, size)
ico(ROOT / 'flowrate.ico', 'app-icon', (16, 24, 32, 48, 64, 128, 256))
ico(ROOT / 'favicon.ico', 'favicon', (16, 32, 48))

# The lettering of the wordmark is outlined, so that it needs no installed font
context = cairo.Context(cairo.ImageSurface(cairo.FORMAT_ARGB32, 1, 1))
context.select_font_face('Noto Sans', cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
context.set_font_size(112)
context.move_to(290, 167)
context.text_path('FlowRate')
letters = {cairo.PATH_MOVE_TO: 'M', cairo.PATH_LINE_TO: 'L', cairo.PATH_CURVE_TO: 'C', cairo.PATH_CLOSE_PATH: 'Z'}
lettering = ' '.join(letters[kind] + ' '.join(f'{number:.3f}' for number in points) for kind, points in context.copy_path())
# Nothing packaged takes a winter wordmark image
for name, color in () if WINTER else (('light', DARK), ('dark', '#FFFFFF')):
    wordmark = save(f'wordmark-on-{name}', f'<g transform="scale(.5)">{svg(MARK, PURPLE)}</g><path fill="{color}" d="{lettering}"/>', 850, 256, 'FlowRate horizontal logo')
    render(wordmark, 1700, 512)

(ROOT / 'Kit.axaml').write_text(f'''<ResourceDictionary xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:sys="using:System">

    <!-- Written by Headphones/build.py. What the client takes from the kit of the application icons besides the
         files. A winter build puts HeadphonesWinter over Headphones (Scripts/bash/winter-icons.sh), and
         with it this file -->

    <!-- Whether this is the winter kit: a winter build also lets snow fall behind the stream tiles -->
    <sys:Boolean x:Key="IsWinterKit">{WINTER}</sys:Boolean>

    <!-- The wordmark of the startup screen. The symbol follows the accent, the lettering the color of the text -->
    <SolidColorBrush x:Key="FlowRateLogoAccentBrush" Color="{{DynamicResource ColorPrimary}}"/>
    <DrawingImage x:Key="FlowRateLogo">
        <DrawingGroup ClipGeometry="M0,0 H850 V256 H0 Z">
            <GeometryDrawing Brush="Transparent" Geometry="M0,0 H850 V256 H0 Z"/>
            <DrawingGroup>
                <DrawingGroup.Transform>
                    <ScaleTransform ScaleX="0.5" ScaleY="0.5"/>
                </DrawingGroup.Transform>
{axaml(MARK)}            </DrawingGroup>
            <GeometryDrawing Brush="{{DynamicResource PrimaryTextBrush}}" Geometry="{lettering}"/>
        </DrawingGroup>
    </DrawingImage>
</ResourceDictionary>
''', encoding='utf-8')

# The Android project links these resources
NAMESPACE = 'xmlns:android="http://schemas.android.com/apk/res/android"'
(ANDROID / 'drawable/ic_launcher_foreground.xml').write_text(f'''<vector {NAMESPACE}
    android:width="108dp" android:height="108dp" android:viewportWidth="768" android:viewportHeight="768">
    <group android:translateX="128" android:translateY="128">
{vector(MARK)}    </group>
</vector>
''', encoding='utf-8')
# No background: Android tints the icons of notifications
(ANDROID / 'drawable/ic_stat_flowrate.xml').write_text(f'''<vector {NAMESPACE}
    android:width="24dp" android:height="24dp" android:viewportWidth="32" android:viewportHeight="32">
    <group>
{vector(COMPACT)}    </group>
</vector>
''', encoding='utf-8')
(ANDROID / 'values/icon_colors.xml').write_text('<resources><color name="flowrate_icon_background">#FF6C63FF</color></resources>\n', encoding='utf-8')
for version in (26, 33):
    monochrome = '<monochrome android:drawable="@drawable/ic_launcher_foreground"/>' if version == 33 else ''
    (ANDROID / f'mipmap-anydpi-v{version}/ic_launcher.xml').write_text(
        f'<adaptive-icon {NAMESPACE}><background android:drawable="@color/flowrate_icon_background"/>'
        f'<foreground android:drawable="@drawable/ic_launcher_foreground"/>{monochrome}</adaptive-icon>\n', encoding='utf-8')
for density, size in (('mdpi', 48), ('hdpi', 72), ('xhdpi', 96), ('xxhdpi', 144), ('xxxhdpi', 192)):
    (ANDROID / f'mipmap-{density}').mkdir(exist_ok=True)
    render(square, size, target=ANDROID / f'mipmap-{density}/ic_launcher.png')


def embed(name, x, y, width, height):
    element = ET.parse(SVG / f'{name}.svg').getroot()
    content = ''.join(ET.tostring(child, encoding='unicode') for child in element if not child.tag.endswith('title'))
    return f'<svg x="{x}" y="{y}" width="{width}" height="{height}" viewBox="{element.get("viewBox")}">{content}</svg>'


board = f'<rect width="1200" height="760" fill="#F5F4F8"/><rect x="610" y="40" width="550" height="680" rx="24" fill="{DARK}"/>'
board += embed('app-icon', 40, 60, 240, 240) + embed('mark-purple', 330, 60, 240, 240)
board += embed('mark-white', 650, 60, 220, 220) + embed('app-icon-square', 900, 80, 180, 180)
for index, size in enumerate((16, 24, 32, 48)):
    board += embed('tray-purple', 40 + index * 70, 360, size, size) + embed('favicon', 330 + index * 60, 360, size, size)
    board += embed('tray-white', 650 + index * 90, 360, size, size)
if not WINTER:
    board += embed('wordmark-on-light', 35, 490, 535, 161) + embed('wordmark-on-dark', 630, 490, 510, 154)
render(save('preview', board, 1200, 760, 'FlowRate asset variants', ROOT), 1200, 760, ROOT / 'preview.png')

for path in (*ANDROID.rglob('*.xml'), ROOT / 'Kit.axaml'):
    ET.parse(path)
for path in ROOT.rglob('*.png'):
    with Image.open(path) as image:
        image.verify()
print(f'{ROOT.name}: {len(list(SVG.glob("*.svg")))} SVG, {len(list(PNG.glob("*.png")))} PNG, two ICO')
