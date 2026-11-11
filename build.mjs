// 构建 TaskbarHost.exe：不需要 dotnet SDK / VS / 管理员权限。
// 依赖（首次自动下载到 tools/，已 gitignore）：
//   - Microsoft.Net.Compilers.Toolset（Roslyn csc，跑在 net48 上）
//   - Microsoft.Web.WebView2 元包（net462 包装 DLL + WebView2Loader.dll）
// 运行依赖：系统已装的 WebView2 Runtime（Edge 内核，Win10/11 一般都有）。
// 用法: node build.mjs [--redownload]
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, copyFileSync, rmSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = dirname(fileURLToPath(import.meta.url));
const tools = join(root, "tools");
const ref = join(tools, "ref");
const compilers = join(tools, "compilers");
const srcDir = join(root, "src");
const framework = "C:/Windows/Microsoft.NET/Framework64/v4.0.30319";

const WEBVIEW2_VERSION = "1.0.2792.45";
const COMPILERS_VERSION = "4.12.0";

function download(url, dest) {
  console.log("下载 " + url);
  execFileSync("curl", ["-sL", "--max-time", "600", "-o", dest, url], { stdio: "inherit" });
}

function unzip(zip, dest) {
  mkdirSync(dest, { recursive: true });
  execFileSync("C:/Windows/System32/tar.exe", ["-xf", zip, "-C", dest]);
}

const cscExe = join(compilers, "tasks", "net472", "csc.exe");
const coreDll = join(ref, "lib", "net462", "Microsoft.Web.WebView2.Core.dll");
const winformsDll = join(ref, "lib", "net462", "Microsoft.Web.WebView2.WinForms.dll");
const loaderDll = join(ref, "build", "native", "x64", "WebView2Loader.dll");

// 全新克隆没有 tools/，curl 写不进去（exit 23），先建目录
mkdirSync(tools, { recursive: true });

if (!existsSync(cscExe)) {
  rmSync(join(tools, "compilers.zip"), { force: true });
  download(
    `https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/${COMPILERS_VERSION}/microsoft.net.compilers.toolset.${COMPILERS_VERSION}.nupkg`,
    join(tools, "compilers.zip"),
  );
  unzip(join(tools, "compilers.zip"), compilers);
}
if (!existsSync(coreDll)) {
  rmSync(join(tools, "webview2.zip"), { force: true });
  download(
    `https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/${WEBVIEW2_VERSION}/microsoft.web.webview2.${WEBVIEW2_VERSION}.nupkg`,
    join(tools, "webview2.zip"),
  );
  unzip(join(tools, "webview2.zip"), ref);
}

const frameworkRefs = [
  "mscorlib", "System", "System.Core", "System.Windows.Forms",
  "System.Drawing", "System.Web.Extensions", "Microsoft.CSharp",
].map((n) => `-r:${framework}/${n}.dll`);

const outExe = join(root, "TaskbarHost.exe");
const args = [
  "-nologo", "-noconfig",
  "-target:winexe", "-platform:anycpu", "-optimize+", "-langversion:latest",
  "-out:" + outExe,
  ...frameworkRefs,
  `-r:${coreDll}`, `-r:${winformsDll}`,
  ...["Program.cs", "Native.cs", "HelperProcess.cs", "NativeTaskbar.cs", "TaskbarForm.cs", "TaskbarDialogForm.cs", "Bridge.cs", "ScreenOffKeeper.cs", "Shim.cs", "TrayIconController.cs"]
    .map((f) => join(srcDir, f)),
];
execFileSync(cscExe, args, { stdio: "inherit" });

copyFileSync(loaderDll, join(root, "WebView2Loader.dll"));
copyFileSync(coreDll, join(root, "Microsoft.Web.WebView2.Core.dll"));
copyFileSync(winformsDll, join(root, "Microsoft.Web.WebView2.WinForms.dll"));
if (!existsSync(join(root, "taskbar-host.json"))) {
  copyFileSync(join(root, "taskbar-host.example.json"), join(root, "taskbar-host.json"));
}
console.log("构建完成: " + outExe);
