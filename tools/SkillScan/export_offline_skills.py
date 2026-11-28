#!/usr/bin/env python3
"""Read-only resource scan. Writes only the selected output directory. Python 3 stdlib."""
from __future__ import annotations
import argparse
import csv
import hashlib
import json
import re
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CJK = re.compile(r'[\u3400-\u4dbf\u4e00-\u9fff]')
# Only explicit placeholder labels, never infer a real name from descriptions.
PLACEHOLDER = re.compile(r'^(?:技能名|测试|被动名-\d+)$|占坑|占位')


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--excel', type=Path, default=ROOT / 'private-server/Lolo/Resource/Excel')
    ap.add_argument('--output', type=Path, default=ROOT / 'artifacts/skill-scan-20261127/offline')
    args = ap.parse_args()
    source, out = args.excel.resolve(), args.output.resolve()
    out.mkdir(parents=True, exist_ok=True)
    docs, fingerprints = {}, {}
    for name in ['Spell', 'PassiveSpell', 'String', 'Text', 'UIStaticText', 'Character', 'Weapon', 'Item', 'SpellCard']:
        path = source / (name + '.json')
        data = path.read_bytes()
        docs[name] = json.loads(data.decode('utf-8-sig'))
        fingerprints[path.name] = {'sha256': hashlib.sha256(data).hexdigest(), 'bytes': len(data)}

    def rows(file, table):
        return docs[file][table]['Datas']

    def index(file, table):
        result = {}
        for row in rows(file, table):
            key = row['ID']
            if key in result and result[key] != row:
                raise ValueError(f'Conflicting duplicate {file}.{table} ID={key}')
            result[key] = row
        return result

    strings = {name: index('String', name) for name in ['StringSpell', 'PassiveDesc', 'StringCharacterName', 'StringItemText']}
    items = index('Item', 'Item')
    active_raw, passive_raw = rows('Spell', 'SpellInfo'), rows('PassiveSpell', 'SpellPassive')
    active, passive = index('Spell', 'SpellInfo'), index('PassiveSpell', 'SpellPassive')
    relations = {'active': defaultdict(list), 'passive': defaultdict(list)}
    unresolved = []

    def text(table, tid):
        row = strings[table].get(tid) if tid else None
        texts = row.get('Text', []) if row else []
        raw = texts[0] if texts else ''
        return {'text_id': tid, 'text_source': f'String.json/{table}', 'text_found': row is not None,
                'name_raw': raw, 'name_zh': raw if CJK.search(raw) else '', 'text': texts}

    def add(kind, sid, relation):
        if not sid:
            return
        target = active if kind == 'active' else passive
        if sid in target:
            if relation not in relations[kind][sid]:
                relations[kind][sid].append(relation)
        else:
            unresolved.append({'kind': kind, 'skill_id': sid, **relation})

    characters = rows('Character', 'Character')
    rules = index('Character', 'LevelRule')
    for char in characters:
        cn = text('StringCharacterName', char['NameID'])
        base = {'entity_type': 'character', 'entity_id': char['ID'], 'name_zh': cn['name_zh'],
                'name_id': char['NameID'], 'name_source': cn['text_source']}
        for field in ['SpellIDs', 'HandSpellID', 'ExSpellIDs', 'PassiveSpellIDs']:
            for sid in char.get(field, []):
                add('passive' if field == 'PassiveSpellIDs' else 'active', sid,
                    {**base, 'via': f'Character.json/Character.{field}'})
        rule = rules.get(char.get('RuleID'), {})
        for level in rule.get('LevelRuleInfo', []):
            add('passive', level.get('PassiveSpellID'), {**base, 'via': 'Character.json/Character.RuleID -> LevelRule.LevelRuleInfo.PassiveSpellID',
                'rule_id': rule['ID'], 'top_level': level['TopLevel']})

    weapons = rows('Weapon', 'Weapon')
    rolls = index('Weapon', 'WeaponSpell')
    for weapon in weapons:
        item = items.get(weapon['ItemID'], {})
        wn = text('StringItemText', item.get('TextID', 0))
        base = {'entity_type': 'weapon', 'entity_id': weapon['ID'], 'item_id': weapon['ItemID'],
                'name_zh': wn['name_zh'], 'name_id': item.get('TextID', 0), 'name_source': wn['text_source']}
        for field in ['NormalSpellID', 'AirNormalSpellID', 'PassiveSpellIDs']:
            value = weapon.get(field, [])
            for sid in value if isinstance(value, list) else [value]:
                add('passive' if field == 'PassiveSpellIDs' else 'active', sid,
                    {**base, 'via': f'Weapon.json/Weapon.{field}'})
        group = rolls.get(weapon.get('RollSpellGroupID'), {})
        for sid in group.get('RollSpellIDs', []):
            add('active', sid, {**base, 'via': 'Weapon.json/Weapon.RollSpellGroupID -> WeaponSpell.RollSpellIDs',
                               'roll_spell_group_id': group['ID']})

    exported = {'active': [], 'passive': []}
    for kind, table in [('active', active), ('passive', passive)]:
        for sid, row in sorted(table.items()):
            variants = []
            if kind == 'active':
                for cfg in row.get('SpellConfigureItems', []):
                    variants.append({'level': cfg['Level'], **text('StringSpell', cfg.get('TextID', 0)),
                                     'hide_in_spell_panel': cfg.get('HideInSpellPanel')})
            else:
                variants.append({'level': None, **text('PassiveDesc', row.get('TextID', 0)),
                                 'hide_in_spell_panel': row.get('HideInSpellPanel')})
            source_names = list(dict.fromkeys(v['name_zh'] for v in variants if v['name_zh']))
            names = [name for name in source_names if not PLACEHOLDER.search(name)]
            if names:
                status = 'linked_zh'
            elif source_names:
                status = 'placeholder_name'
            elif not any(v['text_id'] for v in variants):
                status = 'no_text_id'
            elif not any(v['text_found'] for v in variants):
                status = 'missing_text_row'
            else:
                status = 'empty_or_non_chinese_name'
            exported[kind].append({'kind': kind, 'skill_id': sid, 'name_zh': names[0] if names else '',
                'names_zh': names, 'source_names_zh': source_names, 'name_status': status, 'source': 'Spell.json/SpellInfo' if kind == 'active' else 'PassiveSpell.json/SpellPassive',
                'text_ids': list(dict.fromkeys(v['text_id'] for v in variants)), 'text_variants': variants,
                'characters': [r for r in relations[kind][sid] if r['entity_type'] == 'character'],
                'weapons': [r for r in relations[kind][sid] if r['entity_type'] == 'weapon']})

    stats = {}
    for kind, raw in [('active', active_raw), ('passive', passive_raw)]:
        a = exported[kind]
        stats[kind] = {'source_rows': len(raw), 'unique_ids': len(a), 'duplicate_rows_removed': len(raw)-len(a),
            'with_chinese_name': sum(bool(x['name_zh']) for x in a),
            'without_chinese_name': sum(not x['name_zh'] for x in a),
            'with_source_chinese_text': sum(bool(x['source_names_zh']) for x in a),
            'placeholder_only': sum(x['name_status'] == 'placeholder_name' for x in a),
            'name_status_counts': dict(Counter(x['name_status'] for x in a)),
            'with_character_relation': sum(bool(x['characters']) for x in a),
            'with_weapon_relation': sum(bool(x['weapons']) for x in a),
            'text_variants': sum(len(x['text_variants']) for x in a),
            'nonzero_missing_text_variants': sum(bool(v['text_id']) and not v['text_found'] for x in a for v in x['text_variants'])}
    stats['cross_kind_id_overlap'] = sorted(set(active) & set(passive))
    stats['unresolved_relation_count'] = len(unresolved)
    stats['characters_scanned'] = len(characters)
    stats['characters_with_chinese_name'] = sum(bool(text('StringCharacterName', c['NameID'])['name_zh']) for c in characters)
    stats['weapons_scanned'] = len(weapons)
    stats['weapons_with_chinese_name'] = sum(bool(text('StringItemText', items.get(w['ItemID'], {}).get('TextID', 0))['name_zh']) for w in weapons)
    stats['ui_namespaces_scanned'] = {'Text.json/UIText': len(rows('Text', 'UIText')), 'UIStaticText.json/UIStaticText': len(rows('UIStaticText', 'UIStaticText'))}
    stats['spellcard_item_rows_excluded'] = len(rows('SpellCard', 'SpellCard'))
    result = {'schema_version': 1, 'source_directory': str(source), 'stats': stats, 'source_files': fingerprints,
              'active_skills': exported['active'], 'passive_skills': exported['passive'], 'unresolved_relations': unresolved}
    (out/'skills.json').write_text(json.dumps(result, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')
    for kind, name in [('active','skill-ids.txt'),('passive','passive-skill-ids.txt')]:
        (out/name).write_text(''.join(f"{x['skill_id']}\n" for x in exported[kind]), encoding='utf-8')
    fields = ['kind','skill_id','name_zh','names_zh','source_names_zh','name_status','text_ids','source','characters','weapons']
    with (out/'skills.csv').open('w', encoding='utf-8-sig', newline='') as f:
        writer = csv.DictWriter(f, fieldnames=fields)
        writer.writeheader()
        for kind in ['active','passive']:
            for row in exported[kind]:
                writer.writerow({k: json.dumps(row[k], ensure_ascii=False, separators=(',',':')) if isinstance(row[k],list) else row[k] for k in fields})
    notes = [
        '# 离线技能扫描说明', '',
        '技能 ID 只来自 Spell.json / SpellInfo.Datas[].ID（active）和 PassiveSpell.json / SpellPassive.Datas[].ID（passive）。',
        'skills.csv 以 kind 列严格区分主动、被动，先主动后被动，类型内部按 ID 升序；skills.json 使用 active_skills / passive_skills 独立数组。',
        'skill-ids.txt 仅主动；passive-skill-ids.txt 仅被动。CSV 为 UTF-8 BOM，其余文件为 UTF-8。', '',
        '## 数量与覆盖', '', '|类别|源行|去重 ID|可用中文名|无中文名|角色关联技能|武器关联技能|', '|---|---:|---:|---:|---:|---:|---:|']
    for kind,label in [('active','主动'),('passive','被动')]:
        s=stats[kind]
        notes.append(f"|{label}|{s['source_rows']}|{s['unique_ids']}|{s['with_chinese_name']}|{s['without_chinese_name']}|{s['with_character_relation']}|{s['with_weapon_relation']}|")
    notes += ['', f"总计 {len(active)+len(passive)} 个带类型技能；主动/被动同号数量 {len(stats['cross_kind_id_overlap'])}，同号也保留为不同类型。", '',
        '## 文本关联规则', '',
        '- 已读取 Text.json/UIText（1511 条）与 UIStaticText.json/UIStaticText（2081 条），确认其为 UI 提示、固定界面文案；不同文本表的 ID 不是全局键，禁止用同号 UI 提示充当技能名。',
        '- 主动：SpellConfigureItems[].TextID 精确查 String.json/StringSpell；保留每个等级的 TextID、名称与完整 Text 数组。',
        '- 被动：TextID 精确查 String.json/PassiveDesc。',
        '- 名称取 Text[0]，至少包含一个汉字，并排除显式占位文本才填技能 name_zh。原始首项保留在 text_variants[].name_raw；全部原中文首项保留在 source_names_zh。',
        '- 显式占位规则：整项等于「技能名」「测试」或「被动名-数字」，以及含「占坑」「占位」；标记 placeholder_name，可用名称留空。规则不会声称其余名称均为正式名称。',
        '- 不从描述、图标、技能 ID 前缀或物品名推断技能名称。原表「两件」「三件」等通用标签照录，不人为扩写。',
        '- 每个技能的 names_zh 保留不同等级的所有可用名称，name_zh 为源配置顺序第一个可用中文名。',
        '- TextID=0 表示未指定，不查表。空名、非中文名、缺失记录保留空 name_zh，不补造名称。', '']
    for kind,label in [('active','主动'),('passive','被动')]:
        s=stats[kind]
        notes.append(f"{label}名称状态：`{json.dumps(s['name_status_counts'],ensure_ascii=False)}`；等级/文本变体 {s['text_variants']} 条，其中非零 TextID 未找到文本行 {s['nonzero_missing_text_variants']} 条。")
    notes += ['', '## 角色和武器关联范围', '',
        f"角色表 {len(characters)} 条，中文名匹配 {stats['characters_with_chinese_name']} 条；NameID 精确查 StringCharacterName。关联 SpellIDs、HandSpellID、ExSpellIDs、PassiveSpellIDs，以及 RuleID -> LevelRule.LevelRuleInfo.PassiveSpellID。", '',
        f"武器表 {len(weapons)} 条，中文名匹配 {stats['weapons_with_chinese_name']} 条；Weapon.ItemID -> Item.TextID -> StringItemText。关联 NormalSpellID、AirNormalSpellID、PassiveSpellIDs 与 RollSpellGroupID -> WeaponSpell.RollSpellIDs。", '',
        f"关联字段指向技能主表以外的引用共 {len(unresolved)} 条，写入 skills.json/unresolved_relations，不把这些引用扩充为技能 ID。关系仅表示配置直接/明确间接引用，不能据此认定角色或武器独占技能。", '',
        '未递归追踪战斗脚本、技能内部派生、星级 Para、运行时技能解锁、装备配件与技能卡属性。因此未关联角色/武器不代表技能无用途。覆盖所有主表行，包括敌人、测试、内部、隐藏技能，不以玩家可获得性筛选。', '',
        f"SpellCard.SpellCard 共 {stats['spellcard_item_rows_excluded']} 条只读取用于边界审计，未作为技能 ID 来源，也未使用技能卡物品名覆盖技能名。", '',
        '## 校验与复现', '',
        '脚本拒绝存在内容冲突的主表重复 ID；相同重复记录才去重。导出后重新读取 JSON、CSV、TXT，比对源表 ID 集合、排序、行数和 BOM。校验结果见 validation.json。', '',
        '从工作区根目录运行：', '', '```powershell', 'python tools/SkillScan/export_offline_skills.py', '```', '',
        '仅使用 Python 标准库；资源文件只读。源文件 SHA-256 和字节数记录于 skills.json/source_files，便于确认扫描版本。', '']
    (out/'README.md').write_text('\n'.join(notes), encoding='utf-8')

    # Independent roundtrip across all requested output formats against source ID sets.
    loaded = json.loads((out/'skills.json').read_text(encoding='utf-8'))
    with (out/'skills.csv').open(encoding='utf-8-sig', newline='') as f:
        csv_rows = list(csv.DictReader(f))
    assert (out/'skills.csv').read_bytes().startswith(b'\xef\xbb\xbf')
    assert len(csv_rows) == len(active)+len(passive)
    for kind, name, expected in [('active','skill-ids.txt',active),('passive','passive-skill-ids.txt',passive)]:
        ids = [int(x) for x in (out/name).read_text().splitlines()]
        json_ids = [r['skill_id'] for r in loaded[kind+'_skills']]
        csv_ids = [int(r['skill_id']) for r in csv_rows if r['kind']==kind]
        assert ids == json_ids == csv_ids == sorted(expected)
        assert len(ids) == len(set(ids))
    validation = {'passed': True, 'csv_utf8_bom': True, 'csv_rows': len(csv_rows),
                  'active_unique_ids': len(active), 'passive_unique_ids': len(passive),
                  'checks': ['source ID sets equal JSON/CSV/TXT IDs per kind', 'IDs sorted and unique per kind',
                             'CSV row count equals sum of skill tables', 'CSV UTF-8 BOM present', 'conflicting duplicate source IDs rejected']}
    (out/'validation.json').write_text(json.dumps(validation,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print(json.dumps({'output':str(out),'stats':stats,'validation':validation},ensure_ascii=False,indent=2))

if __name__ == '__main__':
    main()
