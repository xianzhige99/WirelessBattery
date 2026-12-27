# 发布到 GitHub（发版手册）

> 仓库已建好：<https://github.com/xianzhige99/WirelessBattery>（public，默认分支 `main`；许可证自 2026-12-27 起为 **MITNC-1.0（MIT + NO CLAUDE License）**——`the-shop/mitnc` v1.0 官方原文，仅排除 Anthropic 及其关联方，其余条款同 MIT 含商用，见 `LICENSE`；此前版本为 MIT；已有 `v1.4.0`、`v1.4.4`、`v1.6.0` 三个 Release）。
> **从 v1.5.0 起发布由标签驱动、CI 自动完成**：推一个 `v*` 标签 → GitHub Actions 编译、自检、打 zip、生成发布说明并创建 Release。本文按现状写；旧的手动建 Release 步骤收在 §4 作兜底。

## 1. 现状（发版前先看一眼）

| 项 | 现状 |
|---|---|
| 远端 | `origin` → `https://github.com/xianzhige99/WirelessBattery.git`，默认分支 `main`，公开仓库 |
| 远端 `main` | `e2f6dfd`（v1.6.0，2026-12-27 发布）；本地 `main`、`origin/main` 与标签 `v1.6.0` 均在 `e2f6dfd` |
| 远端标签 / Release | `v1.4.0`（zip + exe）、`v1.4.4`（单个裸 exe，无说明）、**`v1.6.0`**（2026-12-27 首次由 CI 自动发布：`WirelessBattery-1.6.0.0-win64.zip` 248,896 B，说明摘自 CHANGELOG + SHA256；`releases/latest` 现指向它） |
| 本地标签 | `v1.3-baseline`（仅本地）、`v1.4.0`（与远端同名但指向不同提交，见下方注意）、`v1.4.4`（`git fetch --tags` 取回，轻量 tag）、`v1.6.0`（注释 tag） |
| CI 工作流 | `.github/workflows/build.yml`：`push main` / PR / 手动 → `build` 任务（`build.ps1 -Clean -Strict` + `tests\run-tests.ps1` + 上传 exe 产物）；`push v* 标签` → 追加 `release` 任务 |
| `release` 任务 | `tools\pack.ps1` 打 zip → `tools\release-notes.ps1 -Version <tag>` 从 `CHANGELOG.md` 摘出本节 → 追加 `SHA256` → 用 runner 自带的 `gh`（`GITHUB_TOKEN`，权限 `contents: write`）`gh release create`；**若该 tag 的 Release 已存在则改成 `gh release edit` + `gh release upload --clobber`** → 重跑是幂等的 |
| 本机环境 | 装了 Git 与 Git Credential Manager（`credential.helper=manager`），`user.name=xianzhige99`；**本机没装 `gh` CLI**（也不需要，CI 在 GitHub 托管 runner 上跑，自带 `gh`） |

> **标签注意（别踩）**：不要用 `git push --tags` / `git push --force --tags`——本地 `v1.4.0` 与远端 `v1.4.0` 同名但指向不同提交（远端 tag 指向 `4297257`），`git fetch` 时就会报 `would clobber existing tag`。发版**只推单个新标签**：`git push origin v1.6.0`。
> 想顺手把本地 `v1.4.0` 对齐成远端那份（可选，不影响发布）：`git tag -d v1.4.0` 然后 `git fetch origin tag v1.4.0`。

## 2. 发新版步骤（推荐：标签触发 CI）

1. **本地验证**（见 §3 清单）：`build.ps1 -Clean -Strict` 零警告、`tests\run-tests.ps1` 全 PASS、`tools\pack.ps1` 产物正常。
2. **版本号与更新记录**：`src/AssemblyInfo.cs` 是版本号唯一真源（或 `build.ps1 -Version x.y.z` 自动写回）；`CHANGELOG.md` 顶部加新一节，标题必须形如 `## 1.6.0 · 2026-12-27`（`release-notes.ps1` 按 `## <版本>` 摘取，摘出来的内容就是 Release 说明）。
   先本地预览一下说明是否非空、正确：
   ```
   powershell -ExecutionPolicy Bypass -File tools\release-notes.ps1 -Version v1.6.0
   ```
3. **提交并推送 `main`**：
   ```
   git status
   git add -A
   git commit -m "feat: v1.6.0 ..."
   git push origin main
   ```
   推送后 CI 的 `build` 任务会自动跑一遍编译 + 自检（绿灯说明远端也能构建）。
4. **打注释标签并只推这一个标签**：
   ```
   git tag -a v1.6.0 -m "1.6.0：一句话摘要"
   git push origin v1.6.0
   ```
5. **看 CI**：仓库页面 → Actions → `build` 工作流里对应 `v1.6.0` 的那次运行：`build` → `release` 两个任务都应成功。失败时点开 `release` 任务的日志看是哪一步（见 §5）。
6. **验收 Release**：Releases 页面出现 `v1.6.0`：
   - 附件是 `WirelessBattery-1.6.0.0-win64.zip`（不再是单个裸 exe）；
   - 说明是 `CHANGELOG.md` 的 1.6.0 一节，末尾有 `SHA256 (WirelessBattery-1.6.0.0-win64.zip): ...`；
   - `https://github.com/xianzhige99/WirelessBattery/releases/latest` 已指向 `v1.6.0`。
   可顺手下载 zip 解压，核对 `build-info.txt` 里的版本与提交，再启动一次确认界面正常。

> `release` 任务只在 `refs/tags/v*` 上运行；普通分支提交不会发布 Release，只会产出 Actions 里的临时 artifact（保留期后自动清理）。

## 3. 发布前检查清单

- [ ] `powershell -ExecutionPolicy Bypass -File build.ps1 -Clean -Strict` → `Build OK`，零警告
- [ ] `powershell -ExecutionPolicy Bypass -File tests\run-tests.ps1` → `ALL PASS`（当前 359 条）
- [ ] `src/AssemblyInfo.cs` 版本号、`CHANGELOG.md` 顶部一节、`README.md` 标题里的版本号三者一致
- [ ] `tools\release-notes.ps1 -Version vX.Y.Z` 输出非空且包含本版全部要点（该脚本必须保持 **UTF-8 带 BOM**，否则中文注释会吞掉下一行代码）
- [ ] `tools\pack.ps1` 跑通，`dist\WirelessBattery-<版本>-win64.zip` 里没有 `settings.ini`、`scan.txt`、`bin/`、`tmp/` 等个人/临时文件
- [ ] `git status` 里没有未预期的改动（`bin/`、`dist/`、`settings.ini`、`tmp/` 都已被 `.gitignore` 排除）
- [ ] 文档与代码一致：`README.md` 功能/截图/数字、`docs/00-交接.md` 的计数与「同步状态」、`docs/02-决策记录.md` 新 ADR 编号
- [ ] 真机冒烟（可选但推荐）：`--once` / `--json` / `--tray` / `--settings` 在 `%TEMP%` 副本里跑一遍，不动自己的 `bin\settings.ini`

## 4. 手动补发 / 兜底（CI 不可用时）

**本地打包与说明**

```
powershell -ExecutionPolicy Bypass -File tools\pack.ps1
powershell -ExecutionPolicy Bypass -File tools\release-notes.ps1 -Version v1.6.0 -OutFile dist\notes.md
# 追加校验值（与 CI 同格式）
$zip = Get-ChildItem dist\WirelessBattery-*-win64.zip | Select-Object -First 1
Add-Content -LiteralPath dist\notes.md -Value "`r`n---`r`nSHA256 ($($zip.Name)): $((Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash)" -Encoding UTF8
```

**网页手动发布**

1. 先按 §2 第 4 步把标签推到远端。
2. 仓库 → Releases → Draft a new release → **Choose a tag** 选刚推的 `vX.Y.Z`。
3. Title 填 `vX.Y.Z`；说明粘贴 `dist\notes.md` 的内容（或直接贴 CHANGELOG 里这一节 + SHA256 行）。
4. 上传 `dist\WirelessBattery-<版本>-win64.zip` → **Publish release**。

**已发布 Release 的修正 / 重传**

- 网页：编辑 Release 说明，或删除旧附件再上传新附件；
- 有 `gh` 的机器：`gh release edit vX.Y.Z --title vX.Y.Z --notes-file dist\notes.md`、`gh release upload vX.Y.Z dist\WirelessBattery-x.y.z.0-win64.zip --clobber`；
- 重跑 CI：Actions → 对应运行 → **Re-run all jobs**（`release` 任务检测到 Release 已存在会自动改说明并覆盖 zip，可安全重跑）。

**撤销一个刚发的版本（慎用：已公开的历史尽量只发新版本修正，不改写）**

1. 网页删除该 Release（或 `gh release delete vX.Y.Z --yes`）；
2. `git push origin :refs/tags/vX.Y.Z`（删远端标签）→ `git tag -d vX.Y.Z`（删本地标签）。

## 5. 常见问题

| 现象 | 原因与处理 |
|---|---|
| `git push` 弹登录框或认证失败 | 本机用 Git Credential Manager（`credential.helper=manager`），按弹窗登录 GitHub 即可；也可用带 `repo` 权限的 PAT。**不要把令牌写进仓库或 URL** |
| `push` 被拒（non-fast-forward） | 远端有新提交：先 `git pull --rebase origin main`，解决后再推；**不要** `push --force` 到 `main` |
| `warning: LF will be replaced by CRLF` | Windows 换行提示，不影响构建与发布 |
| `fatal: tag 'v1.6.0' already exists` | 本地已有同名 tag：`git tag -d v1.6.0` 后重打（仅限未推送的 tag） |
| `tag ... already exists`（远端） | 说明该标签已推过：内容没变就不必动；真要重发得先删远端标签（§4），或直接发下一个补丁版本号 |
| tag 推上去了但没出 Release | 看 Actions：① 标签是否 `v*` 开头；② `release` 任务日志哪一步失败（多为 `pack.ps1` / `release-notes.ps1` 报错或权限问题）；③ 仓库 Settings → Actions 是否允许工作流运行。修好后重跑该运行（幂等） |
| `release` 任务停在 `Publish GitHub Release`（`Process completed with exit code 1`，没有别的线索） | Actions 的 powershell 步骤默认 `$ErrorActionPreference='Stop'`，此时原生程序写 stderr 再配合 `2>$null` 会被当成终止错误（`gh release view` 找不到 Release 时恰好会写 stderr）。工作流该步已改为全程 `Continue` + 显式检查 `$LASTEXITCODE`；以后加类似步骤请沿用同一写法（或改用 `shell: bash`） |
| Release 说明为空或错位 | `CHANGELOG.md` 顶部标题不是 `## x.y.z ...` 格式，或 `tools\release-notes.ps1` 被存成了无 BOM 的 UTF-8（中文注释吞行）。本地 `tools\release-notes.ps1 -Version vX.Y.Z` 预览确认 |
| `git fetch` 报 `would clobber existing tag`（`v1.4.0`） | 本地与远端历史 tag 同名不同指向；忽略即可，发布只推单个新 tag（见 §1 注意） |
| 本机提示 `gh : 无法将“gh”项识别为 cmdlet` | 本机没装 GitHub CLI，不影响发布：自动发布用的是 GitHub runner 自带的 `gh`；手动步骤用网页即可 |
| 想改仓库简介 / 主页 | 仓库 Settings → Description / Website / Topics（例如 `wireless battery tray windows logitech mchose xinput csharp`），与代码发布无关 |

## 6. 命令速查（以 v1.6.0 首次发布为例，下一版把版本号换掉即可）

> v1.6.0 已按此流程发布成功（标签在修复提交 `e2f6dfd` 上：首次实跑的 `Publish GitHub Release` 因 stderr 坑失败，修复后移动 tag 重推，见 §5）。此后工作区应为干净状态。

```
git status                                              # 应只有本次要提交的文件，无 bin/ dist/ settings.ini
powershell -ExecutionPolicy Bypass -File build.ps1 -Clean -Strict
powershell -ExecutionPolicy Bypass -File tests\run-tests.ps1
powershell -ExecutionPolicy Bypass -File tools\release-notes.ps1 -Version v1.6.0

git add -A
git commit -m "feat: v1.6.0 提醒/事件/托盘汇总/设备类型自选/曲线库扩容等（第 2、3 批）"
git push origin main
git tag -a v1.6.0 -m "1.6.0：低电量与事件提醒、托盘汇总、XInput、设备类型自选、GPW 参数说明"
git push origin v1.6.0
```

推完标签后到 Actions 看 `release` 任务绿灯，再到 Releases 确认 `v1.6.0` 的 zip 与 SHA256；需要的话把 zip 解压覆盖到自己的常用目录即可。
