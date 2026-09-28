// 从 electron/main.ts 提取任务栏/窗口助手的 PowerShell 脚本（含内嵌 C#），
// 生成 csharp_taskbar/helpers/ 下可独立运行的 .ps1，供 C# 宿主复用同一套原生能力。
// 用法: node extract-helpers.mjs
import { readFileSync, writeFileSync, mkdirSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "my_typescript");
const mainTs = readFileSync(join(root, "electron", "main.ts"), "utf8");
const lines = mainTs.split(/\r?\n/);

function lineNo(pred, from = 0) {
  for (let i = from; i < lines.length; i++) if (pred(lines[i], i)) return i;
  throw new Error("marker not found");
}

// 1) WIN_TASKBAR_CSHARP 模板字符串
const tsStart = lineNo((l) => l.startsWith("const WIN_TASKBAR_CSHARP = `"));
let tsEnd = tsStart + 1;
while (!lines[tsEnd].endsWith("`;")) tsEnd++;
const csharp = lines
  .slice(tsStart + 1, tsEnd + 1)
  .join("\n")
  .replace(/`;/, "")
  .replace(/\\([\`$\\])/g, "$1");

// 2) JSON 字符串数组（PS 行），范围 [start,end)
function extractStringArray(startMarker, endMarker) {
  const s = lineNo((l) => l.includes(startMarker));
  const e = lineNo((l) => l.includes(endMarker), s);
  const out = [];
  for (let i = s; i <= e; i++) {
    const m = lines[i].match(/^\s*"(.*)",?\s*$/);
    if (!m) continue;
    out.push(JSON.parse(`"${m[1]}"`));
  }
  return out;
}

const taskbarWrapper = extractStringArray("function ensureTaskbarHelperScript", "].join");
const windowHelper = extractStringArray("function windowHelperScript", "].join(\"\\r\\n\")", );

// 组装 win-taskbar-helper.ps1：把 C# 源码插到 @'...'@ 之间
const openIdx = taskbarWrapper.indexOf("$taskbarSource = @'");
const closeIdx = taskbarWrapper.indexOf("'@");
if (openIdx < 0 || closeIdx < 0) throw new Error("taskbar wrapper markers missing");
const taskbarPs = [
  ...taskbarWrapper.slice(0, openIdx + 1),
  csharp.trim(),
  ...taskbarWrapper.slice(closeIdx),
].join("\r\n");

const windowPs = windowHelper.join("\r\n");

const outDir = join(dirname(fileURLToPath(import.meta.url)), "helpers");
mkdirSync(outDir, { recursive: true });
writeFileSync(join(outDir, "win-taskbar-helper.ps1"), taskbarPs + "\r\n", "utf8");
writeFileSync(join(outDir, "win-window-helper.ps1"), windowPs + "\r\n", "utf8");
console.log(`taskbar-helper: ${taskbarPs.length} bytes; window-helper: ${windowPs.length} bytes`);
