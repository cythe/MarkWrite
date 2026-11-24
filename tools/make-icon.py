#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""生成 MarkWrite 的图标（Assets/markwrite-1024.png / .ico / -64.png）。

图形：紫蓝渐变圆角方块 + 白色纸张 + 三行灰线 + 一行黄色高亮和一根光标。
改配色就改下面的 C_TOP / C_BOT / C_LINE / C_HL，然后重新跑：

    python tools/make-icon.py
"""
from PIL import Image, ImageDraw, ImageFilter

S = 1024
C_TOP = (99, 116, 255)      # 渐变起点（偏蓝的紫）
C_BOT = (124, 77, 255)      # 渐变终点
C_LINE = (206, 212, 232)    # 正文行
C_HL = (255, 193, 7)        # 高亮行 / 光标

ROOT = __file__.replace('\\', '/').rsplit('/tools/', 1)[0] + '/Assets/'


def gradient_tile(size):
    img = Image.new('RGBA', (size, size), (0, 0, 0, 0))
    grad = Image.new('RGBA', (size, size))
    gd = ImageDraw.Draw(grad)
    for y in range(size):
        t = y / (size - 1)
        gd.line([(0, y), (size, y)],
                fill=tuple(int(C_TOP[i] + (C_BOT[i] - C_TOP[i]) * t) for i in range(3)) + (255,))
    mask = Image.new('L', (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, size - 1, size - 1], radius=int(size * 0.225), fill=255)
    img.paste(grad, (0, 0), mask)
    return img


def build(size=S):
    img = gradient_tile(size)
    pw, ph = int(size * 0.56), int(size * 0.70)
    x0, y0 = (size - pw) // 2, int(size * 0.15)

    # 纸张投影
    shadow = Image.new('RGBA', (size, size), (0, 0, 0, 0))
    ImageDraw.Draw(shadow).rounded_rectangle(
        [x0, y0 + int(size * 0.025), x0 + pw, y0 + ph + int(size * 0.025)],
        radius=int(size * 0.065), fill=(20, 10, 60, 105))
    img.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(int(size * 0.02))))

    d = ImageDraw.Draw(img)
    d.rounded_rectangle([x0, y0, x0 + pw, y0 + ph], radius=int(size * 0.065), fill=(255, 255, 255, 255))

    lh, gap, n = int(size * 0.048), int(size * 0.086), 4
    block = n * lh + (n - 1) * gap
    y = y0 + (ph - block) // 2
    lx = x0 + int(pw * 0.15)
    maxw = int(pw * 0.70)

    for frac in (1.0, 0.84, 0.94):
        d.rounded_rectangle([lx, y, lx + int(maxw * frac), y + lh], radius=lh // 2, fill=C_LINE)
        y += gap + lh

    d.rounded_rectangle([lx, y, lx + int(maxw * 0.55), y + lh], radius=lh // 2, fill=C_HL)
    cx = lx + int(maxw * 0.60)
    d.rounded_rectangle([cx, y - int(size * 0.009), cx + int(size * 0.019), y + lh + int(size * 0.009)],
                        radius=int(size * 0.0095), fill=C_HL)
    return img


if __name__ == '__main__':
    icon = build()
    icon.save(ROOT + 'markwrite-1024.png')
    icon.save(ROOT + 'markwrite.ico', sizes=[(s, s) for s in (16, 24, 32, 48, 64, 128, 256)])
    icon.resize((64, 64), Image.LANCZOS).save(ROOT + 'markwrite-64.png')
    icon.resize((128, 128), Image.LANCZOS).save(ROOT + 'markwrite-128.png')
    print('写入', ROOT)
