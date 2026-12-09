# -*- coding: utf-8 -*-
"""提取 mod 源码中全部含中文的字符串字面量，按文件输出，供 I18n 词典构建。"""
import re, os, sys, collections

MOD = r'E:\steam\steamapps\common\worldbox\.workbuddy\mod'
OUT = r'E:\steam\steamapps\common\worldbox\.workbuddy\tmp\zh_strings.txt'
FILES = ['ChroniclawHost.cs', 'Chronicler.cs', 'ChronicleRegistry.cs',
         'GameBridge.cs', 'GameDumper.cs', 'ModClass.cs', 'PowerHook.cs',
         'SelfTest.cs', 'TestHarness.cs']

# C# 普通字符串字面量（含转义）
PAT = re.compile(r'"((?:[^"\\]|\\.)*)"')
ZH = re.compile(r'[\u4e00-\u9fff]')

all_zh = collections.Counter()
lines_out = []
for fn in FILES:
    p = os.path.join(MOD, fn)
    if not os.path.exists(p):
        continue
    s = open(p, encoding='utf-8').read()
    found = []
    for ln, line in enumerate(s.splitlines(), 1):
        for m in PAT.finditer(line):
            raw = m.group(1)
            if ZH.search(raw):
                found.append((ln, raw))
                all_zh[raw] += 1
    lines_out.append('========== %s  (%d 条) ==========' % (fn, len(found)))
    for ln, raw in found:
        lines_out.append('%5d  %s' % (ln, raw))
    lines_out.append('')

lines_out.append('========== 去重总计 %d 条 ==========' % len(all_zh))
for raw, n in sorted(all_zh.items()):
    lines_out.append('%4d  %s' % (n, raw))

os.makedirs(os.path.dirname(OUT), exist_ok=True)
open(OUT, 'w', encoding='utf-8').write('\n'.join(lines_out))
print('files:', len(FILES), '| 中文字符串出现次数:', sum(all_zh.values()), '| 去重:', len(all_zh))
print('output:', OUT)
