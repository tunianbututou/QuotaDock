// Reuse the upstream translations; run with node Windows/tools/import-localization.cjs.
const fs = require('fs');
const path = require('path');
const root = path.resolve(__dirname, '../..');
const swift = fs.readFileSync(path.join(root, 'Sources/Localization.swift'), 'utf8');
const table = swift.slice(swift.indexOf('static let table:'));
const rows = {};
for (const match of table.matchAll(/\.(\w+):\s*\[([\s\S]*?)\]/g)) {
  const values = [...match[2].matchAll(/"(?:\\.|[^"\\])*"/g)].map(m => JSON.parse(m[0]));
  if(values.length !== 9) throw new Error(`${match[1]} has ${values.length} translations`);
  const platformWords = [
    ['菜单栏', '系统托盘'], ['選單列', '系統匣'], ['menu bar', 'system tray'],
    ['barre de menus', 'zone de notification'], ['메뉴 막대', '시스템 트레이'],
    ['メニューバー', 'システムトレイ'], ['شريط القوائم', 'علبة النظام'],
    ['barra de menús', 'bandeja del sistema'], ['barra de menus', 'bandeja do sistema']
  ];
  rows[match[1]] = values.map((s, i) => s.replaceAll('⌥⌘B', 'Ctrl+Alt+B').replaceAll(...platformWords[i]));
}
if(Object.keys(rows).length < 90) throw new Error('Translation table was not found');
const body = '// Generated from Sources/Localization.swift. MIT license; do not edit by hand.\nnamespace QuotaDock.Windows.UI;\npublic static partial class Localization\n{\n    private static readonly Dictionary<string, string[]> Table = new()\n    {\n' +
  Object.entries(rows).map(([key, values]) => `        [${JSON.stringify(key)}] = [${values.map(JSON.stringify).join(', ')}],`).join('\n') +
  '\n    };\n}\n';
fs.mkdirSync(path.join(root, 'Windows/QuotaDock.Windows/UI'), {recursive: true});
fs.writeFileSync(path.join(root, 'Windows/QuotaDock.Windows/UI/Localization.Table.g.cs'), body, 'utf8');
console.log(`Imported ${Object.keys(rows).length} phrases in 9 languages`);
