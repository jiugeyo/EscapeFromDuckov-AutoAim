# AutoAim — 子弹自动追踪（逃离鸭科夫 MOD）

面向《逃离鸭科夫》（Escape from Duckov）的子弹自动追踪 MOD。
当准星指向屏幕上的敌人时，MOD 会让枪械的发射方向沿「枪口 → 目标瞄准点」计算，同时**保留原版散射、霰弹、射程、伤害、弹速和弹道逻辑**。

当前版本：**v1.1.1（Release）**

仓库：[jiugeyo/EscapeFromDuckov-AutoAim](https://github.com/jiugeyo/EscapeFromDuckov-AutoAim)  
Release：[v1.1.1](https://github.com/jiugeyo/EscapeFromDuckov-AutoAim/releases/tag/v1.1.1)

## 更新记录

- **v1.1.1**：修复范围圈 Y 轴上下翻转、不跟随鼠标位置的问题。
- **v1.1.0**：性能优化版，物理查询缓存、准星快速路径、两阶段筛选、反射字段安全保护及设置面板改进。

- [功能特性](#功能特性)
- [安装](#安装)
- [使用与热键](#使用与热键)
- [设置项说明](#设置项说明)
- [性能优化设计](#性能优化设计)
- [安全性 / 兼容性](#安全性--兼容性)
- [构建（Release）](#构建release)
- [目录结构](#目录结构)
- [发布产物](#发布产物)
- [已知限制](#已知限制)

---

## 功能特性

- **鼠标范围圈锁定**：以准星为圆心，自动选择范围圈内离准星最近的敌人。
- **枪械原生管线**：通过 `ItemAgent_Gun.OverrideShootPoint(Vector3)` 覆盖隐藏射击点，最终子弹方向仍由游戏枪械原版逻辑处理，散射与距离衰减继续生效。
- **准星射线快速路径**：准星直接指向敌人时，优先用一次 `Physics.RaycastNonAlloc` 命中点作为目标，减少大范围扫描与遍历。
- **物理查询候选缓存**：用 `Physics.OverlapSphereNonAlloc` 按 `damageReceiverLayerMask` 查询候选敌人，替代每 0.2 秒的 `FindObjectsOfType` 全场景扫描和逐敌人组件/数组分配。
- **两阶段目标筛选**：先用缓存的包围球做屏幕空间粗筛，再只对少量候选遍历受击碰撞体做精筛。
- **遮挡检测与目标稳定性**：
  - 对候选目标逐个做枪口到目标的 `Physics.Linecast`，忽略枪口自身碰撞体，查找第一个可见目标；
  - 保留迟滞机制（上一目标允许超出范围圈 10%，新目标需比旧目标近 30% 以上才直接抢锁），并修复旧版粘性目标被跳过后的回退问题。
- **瞄准部位**：自动（准星最近受击部位）/ 头部 / 躯干。
- **移动目标提前量**（可选）：根据目标速度和当前枪械弹速估算子弹飞行时间，对移动目标做提前瞄准。
- **游戏内设置面板**：中文界面、鼠标操作、滚动视图、可调节范围、距离、ADS 限制、显示项、热键重绑定、恢复默认设置。
- **自定义热键**：面板与追踪开关热键可在设置面板内重新绑定（Esc 取消绑定）。
- **性能统计叠加层**（可选）：候选数量、扫描频率/耗时、每帧投影/射线/射线检测次数。
- **安全清理**：目标失效、开关关闭、打开面板、切枪、角色消失、MOD 停用/销毁时清除 `overrideShootPoint`，并带反射字段检查与异常保护。

---

## 安装

### 方式一：直接使用 Release 目录

将 `AutoAim/Release/AutoAim/` 整个文件夹复制到游戏目录：

```
<游戏目录>\Duckov_Data\Mods\AutoAim\
```

确保该文件夹至少包含：

```
AutoAim.dll
info.ini
```

`preview.png`、`README.md` 为可选说明/预览文件。

进入游戏后，在模组管理界面启用「子弹自动追踪」即可（如游戏提示需要重新加载，请按提示操作）。

### 方式二：使用构建脚本

```powershell
cd AutoAim
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

默认会编译到 `AutoAim\Release\AutoAim\`，并自动部署到：

```
D:\Steam\steamapps\common\Escape from Duckov\Duckov_Data\Mods\AutoAim\
```

常用参数：

```powershell
# 自定义游戏目录
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "D:\Steam\steamapps\common\Escape from Duckov"

# 只编译，不部署
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -NoDeploy

# 指定 Roslyn csc.dll
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -CscDll "C:\path\to\csc.dll"
```

> 环境要求：游戏本体；一个可用的 .NET 运行时来运行 Roslyn 编译器（或使用 .NET SDK 打开/构建 `AutoAim.csproj`）。`build.ps1` 默认使用 `..\_tools\roslyn\tasks\netcore\bincore\csc.dll`。

### 配置文件

设置自动保存到：

```
%USERPROFILE%\AppData\LocalLow\TeamSoda\Duckov\AutoAimConfig.json
```

即 Unity 的 `Application.persistentDataPath/AutoAimConfig.json`。首次运行会使用默认设置，修改后约 0.35 秒防抖保存，关闭设置面板时也会立即保存。

---

## 使用与热键

| 默认热键 | 功能 |
| --- | --- |
| `F8` | 打开/关闭设置面板（打开时暂停游戏并释放鼠标） |
| `F9` | 开启/关闭自动追踪 |
| `Esc` | 关闭设置面板 / 取消热键绑定 |

- 设置面板中点击「面板」或「开关追踪」按钮后，按下新按键即可重绑定；按 `Esc` 取消。
- 不允许绑定 `None`、`Esc`、鼠标左/中/右键；如果新按键与另一个热键冲突，两个热键会自动交换。
- 设置面板打开时，暂停时间缩放并释放鼠标；关闭时恢复打开前的状态（且仅在当前时间缩放仍为 0 时恢复，避免误恢复其他系统设置的暂停）。
- 设置面板中可点击「恢复默认设置」。

---

## 设置项说明

| 设置 | 默认值 | 说明 |
| --- | --- | --- |
| 启用自动追踪 | 开 | 主开关；关闭后立即停止覆盖并清除目标。 |
| 追踪范围 | 8.0% | 以准星为圆心的屏幕半径，公式：`Screen.height * rangePercent / 100`（0.5%–30%）。 |
| 最大追踪距离 | 60 m | 0 表示使用当前枪械射程（`BulletDistance`）；最大 500 m。 |
| 仅开镜/ADS 生效 | 关 | 开启后只在右键瞄准状态（`IsInAdsInput`）下追踪。 |
| 瞄准部位 | 自动 | 自动 = 准星最近的受击碰撞体中心；头部 = `HelmatSocket` 附近最近的受击碰撞体中心（找不到时用挂点）；躯干 = 离躯干中心最近的受击碰撞体中心。 |
| 移动目标提前量预判 | 关 | 根据目标速度和枪械弹速估算提前点，默认关闭以保证稳定性。 |
| 显示范围圈 | 开 | 在准星位置绘制追踪范围圆（面板打开时可用于实时预览）。 |
| 显示目标标记 | 开 | 在最终瞄准点绘制标记。 |
| 显示调试连线 | 关 | 绘制枪口到目标点的直线，仅用于验证，实际子弹仍受散射影响。 |
| 显示性能统计 | 关 | 左上角/面板显示候选数、扫描频率、扫描耗时、每帧投影/射线/LOS 次数。 |
| 面板热键 | `F8` | 可自定义。 |
| 追踪开关热键 | `F9` | 可自定义。 |

配置文件字段（`AutoAimConfig.json`）：

```json
{
  "configVersion": 2,
  "enabled": true,
  "rangePercent": 8.0,
  "maxDistance": 60.0,
  "adsOnly": false,
  "aimPart": 0,
  "leadTargets": false,
  "showRangeCircle": true,
  "showTargetMarker": true,
  "showDebugLine": false,
  "showDebugStats": false,
  "panelKey": 288,
  "toggleKey": 289
}
```

> 说明：`aimPart`：`0` 自动、`1` 头部、`2` 躯干；`panelKey`/`toggleKey` 为 Unity `KeyCode` 枚举整数值。

---

## 性能优化设计

### 1. 消除周期性的全场景扫描

旧版实现每 0.2 秒执行一次：

- `FindObjectsOfType<CharacterMainControl>()` 扫描全场景并分配数组；
- 对每个敌人执行 `GetComponentsInChildren<DamageReceiver>(false)` 并新建 `Collider[]` 与 `TargetCandidate`。

新版实现：

- 使用预分配缓冲区 `Collider[256]`（最多自动增长到 4096）执行
  `Physics.OverlapSphereNonAlloc(center, radius, buffer, damageReceiverLayerMask, QueryTriggerInteraction.Collide)`；
  该层掩码与游戏枪械/子弹搜索受击目标使用的 `damageReceiverLayermask` 相同。
- 通过 `DamageReceiver.health.TryGetCharacter()` 把碰撞体映射回角色。
- 候选角色对象和 `List<Collider>` 全部复用（`_candidatePool` + `Dictionary<CharacterMainControl, TargetCandidate>`），稳态下不产生候选/数组 GC 分配。
- 扫描间隔放宽到 0.35 秒；扫描同时计算合并后的碰撞体 `Bounds` 与包围球信息供粗筛使用。
- 候选列表只在主角色/枪械变化、打开面板或重新启用时清空，不再每帧重建。

### 2. 准星射线快速路径

每帧最多一次：

```csharp
Physics.RaycastNonAlloc(cam.ScreenPointToRay(aimScreenPoint), rayHits,
    maxDistance + 25f, damageReceiverLayerMask, QueryTriggerInteraction.Collide);
```

- 命中合法敌对角色且枪口视线可达时，直接选取该目标（自动模式用实际命中点，头部/躯干模式按对应部位取点），跳过范围圈候选遍历。
- 如果射线命中的敌人在候选缓存中不存在（例如刚刷新间隔内新出现），会把下一次候选扫描计时器清零，下一帧立即刷新。

### 3. 两阶段筛选

1. **粗筛**：对每个候选只投影缓存的包围球中心一次，并把包围球半径换算为屏幕余量后与范围圈比较；不通过则直接跳过。
2. **精筛**：仅对粗筛通过的候选遍历其受击碰撞体做屏幕投影，确定最近点并最多保留 5 个顶部候选用于遮挡检测。

### 4. 遮挡检测与顺序修正

- 只从屏幕最近的若干候选中逐个做 `Physics.Linecast(muzzle, point, blockBulletLayers)`，找到第一个可见目标就停止；不再对每个候选都做一次遮挡检测。
- 忽略枪口自身碰撞体的阻挡（通过 MoveTowards 0.75m 的二次检测判定）。
- 修复旧版问题：若上一目标被跳过，而新候选被挡，原实现不会再回退到旧目标。新版按「新目标明显更近（距离平方小于旧目标的 0.49 倍）→ [新目标, 旧目标, 其余]；否则 [旧目标, 新目标, 其余]」顺序逐个做 LOS，确保可见旧目标可回退。

### 5. 每帧开销构成

稳态每帧大致仅为：

- 至多 1 次准星射线检测（`RaycastNonAlloc`）；
- 每个候选 1 次粗筛投影 + 粗筛通过者的精筛投影；
- 当前目标（及必要时少量备选）的 `Linecast` 遮挡检测；
- 每 0.35 秒一次物理球查询与候选缓存刷新。

所有临时数组和候选列表均复用，热路径不产生托管堆分配。开启「显示性能统计」后可在游戏内直接观察这些计数，并用 Unity Profiler 对比优化前后 CPU 占用与 GC Alloc。

### 6. HUD 拆离与按需启用

- HUD 绘制拆到独立的 `AutoAimHud` 组件。
- 当面板未打开、且没有需要显示的叠加层时，HUD 组件 `enabled = false`，完全避免 Unity 调用 `OnGUI` 的事件循环开销。
- 面板打开时只绘制范围圈和面板本身；性能统计与调试内容仅在对应开关开启时绘制。

---

## 安全性 / 兼容性

- **反射字段检查**：启动时通过反射读取 `ItemAgent_Gun.overrideShootPoint`。若游戏更新导致字段不存在，则记录错误并禁用追踪功能，避免「打开覆盖点却无法清理」的锁定风险。
- **异常保护**：追踪更新包裹在 `try/catch` 中；发生异常时只记录一次错误、清理覆盖点并停止追踪，不刷屏。
- **覆盖点清理**：`ClearOverride()` 在目标丢失、关闭追踪、打开面板、切换武器、主角色为空、MOD 停用时都会把该字段设回 `false`。
- **生命周期安全**：
  - 关闭设置面板时仅在 `Time.timeScale == 0` 时恢复打开前的值；
  - 记录并恢复打开面板前的鼠标可见/锁定状态；
  - `InputManager.DisableInput(gameObject)` / `InputManager.ActiveInput(gameObject)` 成对调用。
- **配置兼容**：`configVersion` 字段 + `Clamp()` 校验范围与热键；无效热键会回退到默认值。
- **目标过滤**：跳过自身、非激活、死亡、`Invincible`、`Hidden`、同阵营或非敌对阵营角色（`Team.IsEnemy`）。

---

## 构建（Release）

### 本地 Roslyn 方式（无 .NET SDK 也可）

`build.ps1` 直接调用 Roslyn `csc.dll`：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\AutoAim\build.ps1 -NoDeploy
```

编译参数含 `-optimize+`、`-target:library`、`-nostdlib+`，并引用游戏 `Duckov_Data\Managed` 下的：

- `mscorlib.dll`、`netstandard.dll`
- `TeamSoda.Duckov.Core.dll`、`TeamSoda.Duckov.Utilities.dll`、`ItemStatsSystem.dll`
- `UnityEngine.CoreModule.dll`、`PhysicsModule`、`IMGUIModule`、`TextRenderingModule`、`JSONSerializeModule`、`InputLegacyModule`

产物在 `AutoAim\Release\AutoAim\`，包含 `AutoAim.dll`、`info.ini`、`preview.png`、`README.md`。

### Visual Studio / .NET SDK 方式

工程包含 `AutoAim/AutoAim.csproj`（`netstandard2.1`，默认 `Release` 可由 IDE 选择），修改 `DuckovPath` 指向你的游戏目录后用 IDE 或 `dotnet build -c Release` 构建。`AssemblyInfo.cs` 中版本号为 `1.1.1.0`。

---

## 目录结构

```
.
├── README.md
├── .gitignore
└── AutoAim/
    ├── AssemblyInfo.cs          程序集版本信息
    ├── AutoAim.csproj           标准 .NET 项目（IDE 用）
    ├── AutoAimConfig.cs         配置模型与校验
    ├── AutoAimHud.cs            按需启用的 HUD 绘制组件
    ├── ModBehaviour.cs          MOD 主逻辑（入口、扫描、目标选择、设置面板）
    ├── build.ps1                Release 构建脚本（Roslyn csc）
    ├── info.ini                 MOD 元数据
    ├── preview.png              预览图
    └── Release/AutoAim/         编译后的 MOD 发布目录
        ├── AutoAim.dll
        ├── info.ini
        ├── preview.png
        └── README.md
```

---

## 发布产物

- GitHub Release：[v1.1.1](https://github.com/jiugeyo/EscapeFromDuckov-AutoAim/releases/tag/v1.1.1)，附带可直接解压安装的 `AutoAim-v1.1.1.zip`。
- 仓库内 `AutoAim/Release/AutoAim/` 为同一 Release 编译产物。

---

## 已知限制

- 仅支持玩家主角色持枪；载具、炮塔、投掷物等不在此版本范围内。
- 瞄准点为受击碰撞体中心（或准星射线实际命中点），不是骨骼点；对高速移动目标仍建议开启提前量并接受一定散布。
- 子弹最终方向仍会叠加枪械原有散射；该 MOD 不修改伤害、弹速、射程、散射等数值。
- 物理查询依赖 `GameplayDataSettings.Layers.damageReceiverLayerMask` 与 `DamageReceiver.health.TryGetCharacter()`；如果未来游戏版本改动这些 API，需要同步更新反射/兼容逻辑。
- 未对所有其他 MOD 的 UI/输入管理做兼容性测试。
- 如果游戏更新修改 `ItemAgent_Gun.overrideShootPoint` 字段名，MOD 会记录错误并自动禁用追踪（设置面板仍可打开）。
