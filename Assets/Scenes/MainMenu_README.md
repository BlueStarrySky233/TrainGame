# MainMenu 可自定义说明

这个菜单的**所有**内容——文字、颜色、字体、位置、尺寸、面板——都在场景、预制体和 ScriptableObject 里。脚本只管「按下按钮之后发生什么」。

---

## 场景层级

```
MainMenu.unity
├── Main Camera                 背景相机（你已有的 3D 背景）
├── Directional Light
├── EventSystem
└── Canvas                      CanvasScaler: Scale With Screen Size
    ├── MenuPanelManager        ← 面板导航组件挂这里
    ├── Background              背景图／3D 背景的渲染层
    │
    ├── Panel_Main              主菜单页
    │   ├── Title               LocalizedText: menu.title      ThemedElement: Title
    │   ├── Subtitle            LocalizedText: menu.subtitle   ThemedElement: Subheading
    │   ├── NameField           TMP_InputField + LocalizedText(placeholder)
    │   ├── Btn_Single          Button  → OnClick → MainMenuBehavior.OnSinglePlayer
    │   ├── Btn_Host            Button  → OnClick → MainMenuBehavior.OnHost
    │   ├── Btn_Join            Button  → OnClick → MenuPanelManager.Show("Join")
    │   └── Status              LocalizedText（运行时改 key）
    │
    ├── Panel_Join              加入页
    │   ├── Title               LocalizedText: join.title
    │   ├── AddressField        TMP_InputField
    │   ├── PortField           TMP_InputField
    │   ├── Btn_Connect         Button  → OnClick → MainMenuBehavior.OnJoin
    │   ├── ListTitle           LocalizedText: join.list.title
    │   ├── EntryContainer      Vertical Layout Group  ← LanGameEntry 预制体放这里
    │   └── Btn_Back_Join       Button  → OnClick → MenuPanelManager.Back
    │
    ├── Panel_Lobby             大厅
    │   ├── LobbyTitle          LocalizedText: lobby.title
    │   ├── PlayerListRoot      Vertical Layout Group  ← LobbyPlayerEntry 预制体放这里
    │   ├── Btn_Ready           Button  → MainMenuBehavior.OnToggleReady
    │   ├── Btn_Start           Button  → MainMenuBehavior.OnStartGame
    │   └── Btn_Leave           Button  → MainMenuBehavior.OnLeaveLobby
    │
    ├── Panel_Loading           加载中
    │   └── LoadingLabel        LocalizedText: loading.title
    │
    └── Panel_Error             错误弹窗
        ├── ErrorLabel          LocalizedText（运行时用 SetKey 换消息）
        └── Btn_Back_Error      Button  → MenuPanelManager.Show("Main")
```

`MenuPanelManager` 的 `panels` 列表里，每个 `id` 对应上面一个 `Panel_*` 根对象。

---

## 改外观

### 改颜色、字体、字号

打开 `Assets/Resources/MenuTheme.asset`（没有就从 `Create → BrokenTracks → Menu Theme` 建一个，放到 `Assets/Resources/` 下并改名 `MenuTheme`）。

改任何一个字段，**编辑器里立刻生效**，不用进 Play——`ThemedElement` 是 `ExecuteAlways` 的。

### 单独改某一个元素

选中它，在 `ThemedElement` 上勾 `Override Self`，然后填 `Override Color` / `Override Font Size` / `Override Font`。勾上之后它就不跟主题了。

### 改文字

打开 `Assets/Resources/MenuTexts.asset`，找到对应的 `key`，改 `value`。

界面上的 `LocalizedText` 组件只存 `key`，不存文本。

### 换字体

`MenuTheme` 里 `Title Font` 和 `Body Font` 各填一个 TMP 字体资源。项目里已经有 MiSans 全系列的 SDF：

```
Assets/TextMesh Pro/Fonts/MiSans-Bold SDF.asset         ← 标题
Assets/TextMesh Pro/Fonts/MiSans-Regular SDF.asset      ← 正文
```

---

## 改布局

直接拖。所有元素都是场景里的普通对象，用 RectTransform 拖拽、用 Layout Group 排列。

**加一个按钮并接到已有操作**

1. 复制 `Btn_Single`
2. 改名字、改 `LocalizedText` 的 key（在 `MenuTexts` 里加一条新的）
3. 在 `Button` 的 `OnClick()` 里，把对象拖进去，选 `MainMenuBehavior` → 选方法

不需要改任何脚本。

**加一个新面板**

1. 复制 `Panel_Error`，改名 `Panel_Settings`
2. 在 `MenuPanelManager` 的 `Panels` 列表里加一条：`Id = "Settings"`、`Root = Panel_Settings`
3. 任何按钮的 `OnClick` 调 `MenuPanelManager.Show("Settings")`

---

## 改默认值

打开 `Assets/Resources/MenuSettings.asset`：

| 字段 | 作用 |
|---|---|
| `Default Player Name` | 名字输入框的初始值 |
| `Default Address` | IP 输入框的初始值 |
| `Default Port` | 端口输入框的初始值，留空则用 `NetSettings.port` |
| `Max Name Length` | 名字最大长度，超出会被截断 |
| `Min Port` / `Max Port` | 端口合法范围，越界会拒绝连接 |
| `Enable Single Player` / `Host` / `Join` | 三个按钮的总开关 |
| `Min Players To Start` | 大厅里至少几个人才能开始 |
| `Game Title` / `Version Label` | 标题和版本号 |
| `Game Scene Name` | 按下开始后加载哪个场景 |
| `Main Menu Scene Name` | 返回菜单用 |
| `Net Settings` | 引用 `NetSettings` 资产，不复制字段 |
| `Discovery Refresh Interval` | 发现列表重扫间隔 |
| `Discovery Max Entries` | 发现列表最多显示几条 |

---

## 加背景

场景里已经有一个 3D 背景相机。菜单 UI 的 `Canvas` 是 `Screen Space - Overlay`，会渲染在 3D 之前。

如果想让 UI 在 3D 之上但半透明，把 `Canvas` 改成 `Screen Space - Camera`，指定那个背景相机，再调 `Plane Distance`。

`Canvas` 下的 `Background` 对象是给纯色/图片背景留的槽位。想用 3D 就把它的 `Image` 关掉。

---

## 列表预制体

两个预制体在 `Assets/Prefabs/Menu/`：

**`LobbyPlayerEntry.prefab`** — 大厅里的一行玩家

至少要有：一个 `TMP_Text` 显示名字、一个显示状态、一个可选的高亮图标。`MainMenuBehavior` 会往这些字段里写值。

**`LanGameEntry.prefab`** — 局域网发现列表的一行

一个 `Button` + 一个 `TMP_Text` 显示 `"名字  人数  IP:端口"`。

改样式直接改预制体，所有条目一起变。

---

## 每个脚本的序列化字段

### `MainMenuBehavior`

| 字段 | 作用 |
|---|---|
| `Panel Manager` | 面板导航组件 |
| `Player List Root` | 大厅玩家条目的父物体（要有 Layout Group） |
| `Player Entry Prefab` | 玩家条目预制体 |
| `Discovery List Root` | 局域网条目的父物体 |
| `Lan Entry Prefab` | 局域网条目预制体 |
| `Name Field` | 名字输入框 |
| `Address Field` | IP 输入框 |
| `Port Field` | 端口输入框 |
| `Status Label` | 主菜单底部的状态行 |
| `Error Label` | 错误页的文字 |
| `Lobby Title Label` | 大厅标题（显示人数和种子） |
| `Btn Single / Host / Join / Connect / Ready / Start / Leave` | 各按钮，用于禁用状态 |

### `MenuPanelManager`

| 字段 | 作用 |
|---|---|
| `Panels` | 面板列表：id、根对象、默认选中、进入/退出事件 |
| `Start Panel` | 启动时显示哪个 |
| `Escape Goes Back` | 按 Escape 返回上一个面板 |
| `History Depth` | 返回栈层数 |
| `Enable Transition` | 是否淡入 |
| `Transition Duration` / `Curve` | 淡入时长和曲线 |
| `Editor Preview Panel` | 不进 Play 就在编辑器里显示哪个面板 |

### `ThemedElement`

| 字段 | 作用 |
|---|---|
| `Role` | 语义角色，决定取哪组颜色/字号/字体 |
| `Override Self` | 不跟主题，用下面的覆盖值 |
| `Override Color` / `Font Size` / `Font` | 覆盖值 |
| `Theme` | 留空则用 `MenuTheme.Load()` |

右键组件 → **重新应用主题** 可以手动刷一次。

### `LocalizedText`

| 字段 | 作用 |
|---|---|
| `Key` | `MenuTexts` 里的键 |
| `Runtime Only` | 勾上则编辑器里不刷新 |
| `Texts` | 留空则用 `MenuTexts.Load()` |

---

## 验证

菜单栏 → **BrokenTracks → 检查菜单**。

会报告：未赋值的引用、Manager 里缺失的面板、未知文本键、缺失的预制体、Canvas 没有 Scaler、没有 EventSystem。

---

## 资源位置

```
Assets/Resources/MenuTheme.asset       外观
Assets/Resources/MenuTexts.asset       文本
Assets/Resources/MenuSettings.asset    默认值和开关
Assets/Prefabs/Menu/LobbyPlayerEntry.prefab
Assets/Prefabs/Menu/LanGameEntry.prefab
```

三个 ScriptableObject 如果 `Resources` 里没有，代码会用内置默认值（和当前界面一致），不会报错。想改外观就必须建资产。
