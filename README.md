# UnityGXGameFrame
* 需要odin插件 yooassets插件 unitask插件 fgui插件
* 测试案例：https://github.com/ganxiaohua/GXGame
* 详情知乎：https://zhuanlan.zhihu.com/p/2022215951286899930

集成UI框架(基于fgui),资源加载框架(基于yooAssets)

# 框架总结

## 概述

本框架是数据驱动的游戏开发框架，提供了完整的游戏运行时基础设施和编辑器工具支持。框架分为两个主要部分：

- **GameFrame.Runtime**: 运行时核心框架，提供游戏运行时的所有基础设施
- **GameFrame.Editor**: 编辑器扩展工具，提供开发阶段的辅助工具和可视化编辑器

---

## 一、GameFrame.Runtime 运行时框架

### 1. 核心架构 (Core)

#### 1.1 实体组件系统

普通 `Entity` 支持子实体和组件嵌套，由 `EntityHouse` 管理更新。需要批量处理同类数据时，可以在 `World` 中创建 `EffEntity`，把非托管组件按列存放。

| 类型 | 职责 |
| --- | --- |
| `World` | 管理实体的创建、销毁、组件访问和分组查询 |
| `EffEntity` | 用 `Id + Generation` 标识实体，内部保存世界内的 `ChunkIndex` 和块内的 `RowIndex` |
| `StorageLayout` | 声明组件列和能力系统，按全局块索引记录所属的块和可用的块 |
| `StorageChunk` | 用 `LayoutIndex` 指向所属布局，管理块内的行和组件列，每列用一个 64 位掩码记录启用情况 |

每个 `World` 用一个可扩容的 `StorageChunk[]` 保存所有布局的块。布局和块通过稳定的索引双向关联。以第 2.3 节的移动能力为例，`Mover` 使用第 0 和第 2 块。图中只展开第 0 块的两列业务组件，`row 1` 的位置是 10，移动请求已预留空间，当前停用。

```text
World
  +-- Layouts
  |     [0] Mover  -> [0, 2]
  |     [1] Other  -> [1]
  +-- StorageChunk[]
        [0] LayoutIndex = 0   row 0      row 1      row 2      ...
        |     PositionComp    [X = 0]    [X = 10]   [X = 20]
        |     MoveRequestComp [on]       [off]      [on]
        [1] LayoutIndex = 1
        [2] LayoutIndex = 0
```

读取 `world.GetComp<PositionComp>(entity)` 时，先用 `ChunkIndex` 定位块并校验实体身份，再用组件类型 ID 找到列，检查 `RowIndex` 对应的启用位，最后返回这一行的 `ref`。普通数据列的地址是 **列首地址 + 行号 × 组件大小**。

回调创建实体时可能触发块数组扩容。框架跨回调保存块索引，返回后按索引从当前数组重新取得 `ref StorageChunk`，避免写入旧数组。每块的组件内存独立分配，数组扩容时已有实体不搬行，组件地址保持不变。

`StorageChunk` 内嵌的 `ChunkRows` 只保存实体数组和组件列索引数组的引用。这两张表在块扩容时保持有效。`CapabilityContext` 复用它们读取组件、校验代次，增删组件和刷新分组时再通过 `World` 和 `Owner.ChunkIndex` 取得当前块。

| 想做什么 | 调用方式 |
| --- | --- |
| 判断布局是否预留了这个组件 | `SupportsComponent<T>(entity)` |
| 判断当前行是否启用 | `HasComp<T>(entity)` |
| 修改已启用组件 | `ref var data = ref world.GetComp<T>(entity)`。组件未启用时会抛出异常 |
| 获取或启用组件 | `ref var data = ref world.GetOrAddComp<T>(entity)`。组件已启用时保留原值，缺失时按布局添加 |
| 尝试读取一份副本 | `TryGetComp<T>(entity, out var data)` |
| 启用已预留的普通组件 | `AddCompNoGet<T>(entity)`，或在 `unsafe` 中用返回指针的 `AddComp<T>(entity)`。重复添加会抛出异常 |
| 停用普通组件 | `RemoveComp<T>(entity)` 关闭启用位，释放资源并清零。再次添加从零值开始 |

`GetGroup(matcher)` 首次查询时先排除不可能匹配的布局，再用各块的就绪位和组件启用位计算 `All`、`Any`、`NoneOf`。相同条件返回同一个 `IndexHashSet<EffEntity>`。世界在实体就绪、增删组件和销毁时自动更新集合，调用方只需读取。若上图三行都已就绪，按 `MoveRequestComp` 查询的结果只包含第 0、2 行。

通过 `World` 访问组件应在主线程进行。第 2.5 节的并行任务通过专用上下文访问当前行。移除组件、销毁实体或释放世界后，旧的 `ref` 和指针失效。行号可能复用，应通过 `world.IsAlive(entity)` 判断原实体是否仍然存活。

#### 1.2 实体生命周期管理

```
EntityHouse (实体管理中心)
├── 管理所有活跃实体的更新
├── 支持 Update / LateUpdate / FixedUpdate
└── 与 ReferencePool 配合实现对象复用
```

#### 1.3 场景管理

- `SceneBase`: 场景基类，定义场景生命周期
- `SceneFactory`: 场景工厂，负责场景的创建和切换
- `IScene`: 场景接口，支持自定义场景实现

### 2. 能力系统 (Capability)

**Layout 决定哪些系统遍历实体，激活条件决定系统何时执行。** 每个 `ECCWorld` 为每种已注册的能力创建一个系统实例。同一系统可以处理多个布局，每个实体的跨帧数据保存在自己的伴生组件中。

#### 2.1 注册系统与定义布局

1. 在世界的 `OnInitialize` 中初始化标签和实体容量，调用 `AllComponents.AddComponents(this)` 注册普通组件，再调用 `AllCapability.Register(this)` 注册系统及其伴生组件。
2. 用 `DefineLayout<TLayout>(estimatedCount, chunkCapacity)` 声明布局。`estimatedCount` 是预估实体数，设为 0 表示按需分配。`chunkCapacity` 是每块的行数，范围为 1 到 64。例如 `(64, 32)` 会预分配两块，实体超过 64 个时还能扩容。
3. 调用 `BuildLayouts()` 冻结布局，建立每个系统要遍历的布局列表。之后创建实体时选择布局，实体终身使用该布局。

| 布局声明 | 注册内容 |
| --- | --- |
| `Include<T>()` | 为组件预留一列。每个 `ECCWorld` 布局都需要声明 `CapabilityComponent` |
| `BindCapability<TSystem>()` | 指定遍历此布局的能力系统，同时预留对应的伴生组件列 |

以战斗项目 `BattleBaseWorld.Entity.cs` 中的 `RegisterBattleLayouts()` 为例，局部函数 `Simulated` 声明所有模拟单位共用的组件和能力。`Player` 在它的基础上增加输入组件和操作能力。

| 布局 | 复用的声明 | 专属能力或用途 |
| --- | --- | --- |
| `UnitAuto` | `Simulated` | `BehaviorTreeCapability` 驱动 AI |
| `UnitOperate` | `Player` | `InputPlayerCapability` 采集本地输入，`PlayerCameraCapabiliy` 控制相机 |
| `UnitRemoteOperate` | `Player` | 主机接收远端输入，与本地玩家共用 `AppOperateCapability` |

客户端使用 `ReplicaAuto`、`ReplicaOperate` 和 `ReplicaRemoteOperate`，只有本地玩家副本运行 `ReplicaInputCapability`。角色类型在创建时确定。

#### 2.2 创建与调度

调用 `CreateEntity<TLayout>()` 分配一行。只有一个布局时可用 `CreateEntity()`。未声明布局时，框架会为已注册的普通组件预留默认布局，能力系统仍需在显式布局上绑定。

- **普通业务组件**初始停用。工厂先用 `AddCompNoGet<T>()` 启用，再用 `GetComp<T>()` 写值，也可用生成的 `AddXXX(entity, value)` 一次完成。临时组件留到需要时添加。
- **伴生组件**随实体创建自动启用，不能手动增删。系统仍需通过 `ShouldActivate` 判定才能激活。
- **标签组件** `CapabilityComponent` 由 `ECCWorld` 在创建时自动添加并初始化。

普通 `World` 在创建时就将实体加入匹配的分组。`ECCWorld` 需要在依赖数据就绪后调用一次 `FinishEntityCreation(entity)`，例如先准备好玩家槽位和初始武器。初始化完成后，实体才会进入分组、能力更新和延迟销毁流程。

```text
CreateEntity<TLayout>() -> Add 业务组件并赋值 -> FinishEntityCreation(entity)
  -> 按布局声明顺序调用 OnInitialize -> 实体就绪

每次调度，按实体判断
  未激活且 ShouldActivate 为真   -> OnActivated -> TickActive
  已激活且 ShouldDeactivate 为假 -> TickActive
  已激活且 ShouldDeactivate 为真 -> OnDeactivated

DestroyEntity(entity)
  -> 按声明逆序逐个处理系统 -> 若已激活则 OnDeactivated -> OnDestroy
  -> 逆序释放已启用的组件 -> 回收行
```

- `UpdateMode` 选择 `Update`、`FixedUpdate` 或 `LateUpdate`。`ECCWorldUnityEcs` 还支持 `FixedUpdateForEndEcs`。同阶段按 `TickGroupOrder` 从小到大执行，同值按注册顺序执行。
- 在同一系统遍历期间新创建的实体等下次遍历，后续系统可以处理已就绪的新实体。
- 只有少数实体满足激活条件时，可继承 `MaskedCapabilitySystem<TState>`，在 `GetActivationMask(in CapabilityMask mask)` 中按位组合组件条件。例如 `mask.Get<A>() & (mask.Get<B>() | mask.Get<C>()) & ~mask.Get<D>()` 要求 A 和 B、C 中的至少一个，同时排除 D。布局未预留的组件返回 0。系统只处理就绪行。
- 掩码只预筛未激活的行，命中后仍可重写 `ShouldActivate` 判断业务数据，默认返回 `true`。已激活行继续由 `ShouldDeactivate` 决定何时停用。回调增删组件后，后续行按最新掩码匹配，`GetActivationMask` 可能多次执行，应保持无副作用。
- 如果有布局声明了 `DestroyComp`，`ECCWorld` 会在 `BuildLayouts()` 时缓存该组件的分组。给就绪实体添加 `DestroyComp` 即可请求延迟销毁，调用 `RemoveComp<DestroyComp>(entity)` 可在销毁前撤销请求。
- 派生 World 通过调用 `DestroyPendingEntities()` 决定何时处理标记。`ECCWorld` 不会自动调用它。战斗项目在 `BattleBaseWorld.OnFixedUpdate()` 最后一行调用，当前固定步的能力和系统添加的标记会在本次处理。暂停固定步期间，请求会保留。
- 每次调用对分组取一次快照，逐个销毁仍带标记的实体。空组直接跳过。销毁回调中新加入分组的实体留到下次调用，同批实体的销毁顺序不保证。需要立即销毁时直接调用 `DestroyEntity(entity)`。
- `IsCapabilityActive<TSystem>(entity)` 查询激活状态。用 `ref` 取得 `CapabilityComponent`，成对调用 `Block` 和 `UnBlock` 屏蔽、恢复系统 `Tags` 中的标签。屏蔽期间跳过判定和执行，保留激活状态。
- 七个生命周期回调的首参都是 `in CapabilityContext context`。上下文提供当前实体的组件访问入口，回调中即使发生块数组扩容，也可继续通过它访问仍存活的当前实体。`context.GetComp<T>()` 返回引用，`context.HasComp<T>()` 判断组件是否启用，`context.TryGetComp<T>(out var value)` 读取副本。每次访问都校验实体代次和组件启用位。
- 当前实体的 `AddComp<T>()` 和 `GetOrAddComp<T>()` 都返回引用。前者重复添加会报错，后者仅在组件缺失时添加。`RemoveComp<T>()` 会释放组件，实体失效或组件不存在时返回 `false`。增删沿用 `World` 的布局检查、固定能力状态保护和分组更新，需要显式重新匹配分组时可调用 `Reactive<T>()`。
- `SetComp<T>(in value)` 覆盖已存在的整个值组件，`AddOrSetComp<T>(in value)` 还会在缺失时添加。只改绑定字段时使用生成的 `context.SetXxx(...)` 或 `context.AddOrSetXxx(...)`，以保留其他字段。持有外部资源的组件使用 `context.AddXxxExternal(...)` 等专用接口初始化，避免整组件赋值覆盖资源句柄。
- `context.Owner` 是当前实体的 `EffEntity`。跨实体访问仍通过 `World`。移除组件或销毁实体后，停止使用先前取得的引用。即使同一行立即被复用，旧上下文的 `HasComp`、`TryGetComp` 和 `RemoveComp` 也会返回 `false`，获取引用、写入和 `Reactive` 会抛出 `InvalidOperationException`。
- `CapabilityContext` 是仅供同步回调使用的 `readonly ref struct`。异步操作开始前复制 `context.Owner` 并记录 `World.Versions`。`await` 返回后先核对世界版本和 `World.IsAlive(entity)`，再按业务需要检查能力是否仍然激活或请求是否已过期。重新获取组件，避免跨 `await` 持有引用。

#### 2.3 从零实现一个移动能力

收到移动请求时沿 X 轴移动，撤销请求后停下。位置属于普通组件，累计移动时间保存在伴生组件中。本例使用战斗项目的 `GamePlay.Runtime` 程序集和生成配置。

**第一步，定义业务组件。** 在 `ComponentsPath` 配置的组件目录中创建 `MoveComponents.cs`。普通组件使用非托管结构体，资源清理由 `Dispose` 负责。

```csharp
using GameFrame.Runtime;

namespace GamePlay.Runtime
{
    public struct PositionComp : EffComponent
    {
        public float X;
        public void Dispose() { }
    }

    public struct MoveRequestComp : EffComponent
    {
        public float Speed;
        public void Dispose() { }
    }
}
```

**第二步，定义伴生组件。** 每个系统使用独立的非托管状态类型，按 `<系统名>.Accompanying.cs` 命名文件。这里将 `MoveCapability.Accompanying.cs` 与系统放在同一目录。

- 需要保存数据时实现 `ICapabilityState`。托管资源可通过句柄持有，释放时要能安全处理零值。
- 没有实例字段时实现 `IEmptyCapabilityState`，保留空的 `Dispose()`。初始化、更新和销毁回调使用临时的 `ref state`，跳过实体状态查找。添加实例字段时要改回 `ICapabilityState`。

两种状态都按列注册和存储，每个实体占用独立的一行，空结构体每行占 1 字节。`HasComp`、`GetCompPtr` 和调试面板仍访问实际组件列。

```csharp
using GameFrame.Runtime;

namespace GamePlay.Runtime
{
    public struct MoveCapabilityStateComp : ICapabilityState
    {
        public float MovingSeconds;
        public void Dispose() { }
    }
}
```

**第三步，实现 `MoveCapability.cs`。** 本例的 `state` 引用当前实体的伴生组件。移动请求的启用位控制激活和停用，停用后累计时间仍然保留。

```csharp
using GameFrame.Runtime;

namespace GamePlay.Runtime
{
    public sealed class MoveCapability : MaskedCapabilitySystem<MoveCapabilityStateComp>
    {
        public override CapabilitysUpdateMode UpdateMode { get; protected set; }
            = CapabilitysUpdateMode.Update;

        protected override ulong GetActivationMask(in CapabilityMask mask)
            => mask.Get<MoveRequestComp>();

        protected override bool ShouldDeactivate(in CapabilityContext context, ref MoveCapabilityStateComp state)
            => !context.HasComp<MoveRequestComp>();

        protected override void TickActive(in CapabilityContext context, ref MoveCapabilityStateComp state,
            float deltaTime, float realElapseSeconds)
        {
            ref var position = ref context.GetComp<PositionComp>();
            position.X += context.GetComp<MoveRequestComp>().Speed * deltaTime;
            state.MovingSeconds += deltaTime;
        }
    }
}
```

**第四步，生成注册表。** 确认能力所在程序集已列入 `AssemblyNames`。等待 Unity 编译完成，在非播放模式下执行 **GX框架工具 → 脚本生成 → 生成组件绑定脚本**。此操作会清空 `CompOutPutPath` 后重新生成组件访问代码、释放表和能力注册表。手写文件放在输出目录之外。只新增能力及伴生组件时，可以单独执行 **生成Capabilitys绑定脚本**。

**第五步，在 `MoveWorld.cs` 中声明布局。** 示例使用项目已有的 `CapabilityTags.Tag_Count`。`AllComponents.TotalComponents` 已经包含伴生组件数量。

```csharp
using GameFrame.Runtime;

namespace GamePlay.Runtime
{
    public sealed class MoveWorld : ECCWorld
    {
        private readonly struct Mover { }

        public override void OnInitialize(int count)
        {
            base.OnInitialize(count);
            InitCapabilitys(CapabilityTags.Tag_Count);
            EstimateChildsCount(64);
            AllComponents.AddComponents(this);
            AllCapability.Register(this);

            DefineLayout<Mover>(64, 32)
                .Include<CapabilityComponent>()
                .Include<PositionComp>()
                .Include<MoveRequestComp>()
                .Include<DestroyComp>()
                .BindCapability<MoveCapability>();
            BuildLayouts();
        }

        public EffEntity Spawn(float x)
        {
            var entity = CreateEntity<Mover>();
            AddCompNoGet<PositionComp>(entity);
            GetComp<PositionComp>(entity).X = x;
            FinishEntityCreation(entity);
            return entity;
        }
    }
}
```

**第六步，验证移动和停用。** 在引用 `GameFrame.Runtime` 和 `GamePlay.Runtime` 的方法体中执行以下独立示例。它手动推进两帧，并在离开作用域时释放世界。

```csharp
using var world = new MoveWorld();
world.OnInitialize(AllComponents.TotalComponents);
var entity = world.Spawn(10f);
UnityEngine.Debug.Assert(world.SupportsComponent<MoveRequestComp>(entity));
UnityEngine.Debug.Assert(!world.HasComp<MoveRequestComp>(entity));
UnityEngine.Debug.Assert(world.HasComp<MoveCapabilityStateComp>(entity));
var moving = world.GetGroup(Matcher.SetAll(ComponentsID<MoveRequestComp>.TID));

world.AddCompNoGet<MoveRequestComp>(entity);
world.GetComp<MoveRequestComp>(entity).Speed = 4f;
world.OnUpdate(0.5f, 0.5f);
UnityEngine.Debug.Assert(moving.Count == 1);
UnityEngine.Debug.Assert(world.GetComp<PositionComp>(entity).X == 12f);
UnityEngine.Debug.Assert(world.GetComp<MoveCapabilityStateComp>(entity).MovingSeconds == 0.5f);

world.RemoveComp<MoveRequestComp>(entity);
world.OnUpdate(0.5f, 0.5f);
UnityEngine.Debug.Assert(moving.Count == 0);
UnityEngine.Debug.Assert(world.GetComp<PositionComp>(entity).X == 12f);
UnityEngine.Debug.Assert(!world.IsCapabilityActive<MoveCapability>(entity));

world.DestroyEntity(entity);
```

在框架管理的场景里，可以通过 `AddComponent<MoveWorld, int>(AllComponents.TotalComponents)` 创建世界，由框架驱动更新和释放。

#### 2.4 GOAP 批量规划

在 `GameFrame.Runtime` 和 `GameFrame.Runtime.Components` 命名空间下使用 GOAP。项目需要 Unity Collections 和 Burst。已有项目更新后重新生成组件绑定，让 `GOAPComp` 进入注册表和释放表。手动注册时，先注册 `CapabilityComponent`、`GOAPComp` 和 `GOAPCapability`。

在已有 ECCWorld 的布局中声明规划能力。下面的 `Npc` 是布局标记，`ReachGoal` 和 `MoveAction` 分别是业务实现的 `IGOAPGoal` 和 `GOAPActionBase`。

```csharp
// 声明阶段，在 BuildLayouts() 之前执行。
DefineLayout<Npc>(128, 32)
    .Include<CapabilityComponent>()
    .Include<GOAPComp>()
    .BindCapability<GOAPCapability>();

// 创建阶段，在 BuildLayouts() 之后执行。
var entity = CreateEntity<Npc>();
var agent = GOAPComp.Create();
this.AddGOAPCompExternal(entity, agent);
agent.AddGoal<ReachGoal>();
agent.AddAction<MoveAction>();
FinishEntityCreation(entity);
```

每个实体独占一个 Agent。组件负责释放 Agent，调用方无需再调用 `agent.Update` 或手动回池。没有接入 ECC 的调用方仍可同步使用 `GOAPAgent.Update` 或 `GOAPPlan.Plan`。

- **固定步 N** 在主线程选择目标，复制需要重规划的 Agent 的状态、动作条件、效果和代价，遍历结束后一起提交独立的 Burst Job。
- **固定步 N+1** 先等上一批搜索完成，再按实体遍历顺序校验和应用路径。两个固定步可以处于同一渲染帧。首次等待期间不启动动作，重新规划时仍合法的当前动作可以继续，旧路径不会启动下一项。
- `SetFinishedAction` 表示本次规划结束。已满足目标和无解都会返回空路径并通知一次。实体销毁或输入改变导致旧结果失效时，不通知旧请求。目标、动作回调和组件读写始终留在主线程。
- Profiler 中可查看 `GOAP.Schedule` 和 `GOAP.CompletePrevious`。每个世界会保留搜索工作区供后续固定步复用，释放世界时会完成在途任务并回收内存。

#### 2.5 按 Chunk 并行计算

当每个实体都能独立计算时，可以让同一能力的多个块并行执行。主线程按原顺序处理标签、激活和停用，并收集有效行。每次 Job 迭代独占一个块，逐行更新组件和伴生状态。框架等待所有块计算完成后再执行下一个能力，后续能力在同一次更新就能读到这些变化。

沿用第 2.3 节的组件、伴生状态和布局，用以下代码**替换**该节的 `MoveCapability.cs`。程序集需引用 `GameFrame.Runtime`、`Unity.Burst` 和 `Unity.Collections`。示例根据移动请求更新 X 坐标并累计移动时间。原来的 `BindCapability<MoveCapability>()` 保持不变。

```csharp
using GameFrame.Runtime;
using Unity.Burst;

namespace GamePlay.Runtime
{
    [BurstCompile]
    public struct MoveJob : IParallelCapabilityJob<MoveCapabilityStateComp>
    {
        public ChunkJobBatch<MoveCapabilityStateComp> Batch { get; set; }
        public ChunkRead<MoveRequestComp> Request;
        public ChunkWrite<PositionComp> Position;
        public float SpeedScale;

        public void Execute(int index) => Batch.Execute(index, this);

        public void Execute(in ParallelCapabilityContext context, ref MoveCapabilityStateComp state)
        {
            ref var position = ref context.Write(Position);
            position.X += context.Read(Request).Speed * SpeedScale * context.DeltaTime;
            state.MovingSeconds += context.DeltaTime;
        }
    }

    public sealed class MoveCapability : ChunkCapabilitySystem<MoveCapabilityStateComp, MoveJob>
    {
        public float SpeedScale { get; set; } = 1f;

        public override CapabilitysUpdateMode UpdateMode { get; protected set; }
            = CapabilitysUpdateMode.Update;

        // 这里显式写出两个默认值，沿用默认值时可以省略。
        protected override int ParallelThreshold => 64;
        protected override int ParallelEntityThreshold => 4096;

        protected override ulong GetActivationMask(in CapabilityMask mask)
            => mask.Get<MoveRequestComp>() & mask.Get<PositionComp>();

        protected override bool ShouldDeactivate(in CapabilityContext context, ref MoveCapabilityStateComp state)
            => !context.HasComp<MoveRequestComp>() || !context.HasComp<PositionComp>();

        protected override MoveJob CreateJob(ref ChunkAccess access) => new MoveJob
        {
            Request = access.Read<MoveRequestComp>(),
            Position = access.Write<PositionComp>()
        };

        protected override void PrepareJob(ref MoveJob job) => job.SpeedScale = SpeedScale;
    }
}
```

用第 2.3 节的 `world.Spawn(99f)` 创建实体并添加速度为 4 的请求。保持默认倍率，调用 `world.OnUpdate(0.5f, 0.5f)` 后，X 坐标为 101，累计移动时间为 0.5 秒，移动请求仍然存在。调用 `world.RemoveComp<MoveRequestComp>(entity)` 后，下一次更新时 `ShouldDeactivate` 会停用该能力。

- **注册时声明一次。** 每个系统实例在注册时调用一次 `CreateJob`。此时已设置 `World` 和 `ID`，布局可能还未构建。每种普通组件只声明一次，读写同一列使用 `Write<T>()`。框架缓存组件 ID 和 Job 模板。句柄可跨帧复用，不能跨系统、跨 World 或在 World 重建后沿用。
- **更新动态参数。** 如果原先在 `CreateJob` 里读取每轮变化的值，请移到 `PrepareJob(ref TJob job)`。主线程收集到候选行后复制模板，并调用此方法更新副本，示例中更新的是 `SpeedScale`。没有动态参数时可省略这个方法。保留模板中的句柄，时间和块数据由框架每轮提供。最终筛选仍会跳过缺少任一声明列的行。
- **限制写入范围。** `Batch` 使用自动属性，`Execute(int index)` 必须原样转发索引。启用 Unity 集合安全检查时，访问块数组会校验并行迭代范围。单行计算仅访问当前行和 `ref state`，不要跨行读写、调用 `World`、访问 Unity 对象或通过指针、句柄间接修改共享资源。
- **处理结构变化。** 需要增删组件或销毁实体时，在同一更新阶段安排一个 `TickGroupOrder` 更大的普通 `CapabilitySystem`，由它在主线程读取计算结果并执行这些操作。若前一行的计算必须立即影响后一行的激活判断，请继续使用串行能力。
- **复用块列表。** 同一 World 的 Chunk 系统串行共用块列表，首次收集到有效块时分配，按需扩容。计算结束后归还。收集期间若嵌套执行其他阶段的 Chunk 系统，World 会按嵌套深度另借块列表，销毁时统一释放。不要跨轮保存 `Batch` 或其中的数组视图。

**选择阈值。** 有效块数和有效实体数必须同时达到两个阈值，框架才会并行调度，否则同步运行同一 Job。轻量移动或稀疏更新可优先测试同步路径。对比时将 `ParallelThreshold` 设为 `int.MaxValue` 可强制同步，将两个阈值都设为 1 可测试并行。应按目标设备上的完整更新时间选择配置。

在 Unity Test Runner 的 EditMode 下运行 `GameFrame.Chunk.Tests` 里的常规测试，验证生命周期、双阈值和后续系统能否读到更新后的组件。单独运行显式基准 `ChunkCapabilityBenchmarks.MeasureFullMatrix`，结果写入 `Library/ChunkBenchmarks.csv`。基准分别强制运行原有串行、Burst 同步、Burst 并行三种模式，便于在同一负载下比较。用 `total_p50_ms` 和 `total_p95_ms` 比较完整固定步耗时。

编辑器 Profiler 中的 `ChunkCapability.Collect` 记录收集、筛选和准备 Job 的耗时。CSV 仅为并行路径填写 `schedule_*` 和 `complete_*`，对应 `ChunkCapability.Schedule` 和 `ChunkCapability.Complete`。前者记录提交开销，后者记录主线程执行 `JobHandle.Complete()` 的时间，包含等待和主线程参与的计算。同步路径的 `Complete` 标记覆盖整个 `job.Run()`。各项分位数独立计算，不能直接相加。

### 3. 资源管理 (Assets)

基于 **YooAsset** 的资源管理模块：

| 类 | 功能 |
|----|------|
| `AssetManager` | 资源管理器单例，统一资源加载入口 |
| `IAssetHandle` | 资源句柄接口 |
| `DefaultAssetHandle` | 默认资源句柄实现 |
| `SceneHandle` | 场景加载专用句柄 |
| `TextAssetHandle` | 文本资源句柄 |
| `IAssetReference` | 资源引用接口，管理资源生命周期 |

**特性：**
- 异步资源加载（基于 UniTask）
- 引用计数自动管理
- 延迟释放机制（Dying Asset Cache）
- 支持 Addressables 和 Resources 两种加载方式

### 4. UI 系统 (UI)

基于 **FairyGUI** 的 UI 管理模块：

| 类 | 功能 |
|----|------|
| `UISystem` | UI 系统单例，管理所有面板 |
| `Panel` | 面板基类，定义面板生命周期 |
| `PanelMode` | 面板模式（Normal / Mono）|
| `PanelFlag` | 面板标志（Persistent / NonTopmost 等）|
| `TransitionPanel` | 支持过渡动画的面板 |
| `LoopList` | 循环列表组件 |

**特性：**
- 面板栈管理（支持 Mono 模式弹窗）
- 面板状态管理（Open / Hide / Destroy）
- 自动层级排序
- 键盘事件处理支持
- 面板缓存和延迟销毁

### 5. 状态机 (FSM)

有限状态机实现：

| 类 | 功能 |
|----|------|
| `FsmController` | 状态机控制器 |
| `FsmState` | 状态基类 |
| `FsmTaskController` | 支持 UniTask 的状态机 |

### 6. 对象池系统

#### 6.1 引用池 (ReferencePool)
用于管理脚本对象的复用：
- 自动扩容和缩容
- 定期清理未使用的引用
- 线程安全实现

#### 6.2 对象池 (ObjectPool)
```
ObjectPoolManager
├── CreateObjectPool<T>() - 创建对象池
├── GetObjectPool<T>() - 获取对象池
└── DeleteObjectPool<T>() - 删除对象池
```

#### 6.3 GameObject 池 (GameObjectProxy)
```
GameObjectPool
├── 基于 Prefab 的对象池
├── 异步加载支持
└── 自动回收机制
```

### 7. 定时器系统 (Timer)

| 类 | 功能 |
|----|------|
| `TimerSystem` | 基于优先队列的定时器管理 |
| `UniqueTimer` | 可取消的定时器 |
| `WaitTime` | 等待时间工具类 |

**特性：**
- 使用可变优先队列（MutablePriorityQueue）
- 支持定时器的取消和重新调度

### 8. 数据结构 (DataStructure)

框架提供了多种高效数据结构：

| 数据结构 | 说明 |
|----------|------|
| `ArrayEx` | 扩展数组，支持快速操作 |
| `BitList` | 位列表，节省内存 |
| `BulkList` | 批量列表 |
| `DDictionary` | 双键映射 |
| `DoubleMap` | 双向映射 |
| `MutablePriorityQueue` | 可变优先队列 |
| `JumpIndexArray` | 跳跃索引数组 |

### 9. 事件系统 (EventPool)

- `IEvent` / `EventData`: 事件接口和数据
- `AssetEvent`: 资源事件

### 10. 调试工具 (Debug)

| 类 | 功能 |
|----|------|
| `Debugger` | 日志系统 |
| `Profiler` / `TimeProfiler` | 性能分析 |
| `MemoryProfiler` | 内存分析 |
| `AssertHelp` | 断言帮助类 |

### 11. 任务系统 (Task)

- 基于 **UniTask** 的异步编程支持
- `AwaiterTask`: 等待任务
- `IHandle`: 句柄接口

---

## 二、GameFrame.Editor 编辑器框架

### 1. 实体可视化工具 (EnitiyGraph)

运行时实体结构可视化编辑器：

| 类 | 功能 |
|----|------|
| `EnitiyGraphWindow` | 实体图形窗口 |
| `EnitiyGraphView` | 实体图形视图 |
| `EntityView` | 实体节点视图 |
| `ComponentView` | 组件节点视图 |
| `CapabilityView` | 能力节点视图 |

**功能：**
- 实时显示运行时实体层次结构
- 支持搜索组件和能力
- 双击节点快速定位
- 运行时调试专用

### 2. UI 工具 (UI)

#### 2.1 FGUI 导出工具
| 类 | 功能 |
|----|------|
| `FGUIExporter` | FGUI 组件导出工具 |
| `FGUIChecker` | FGUI 资源检查器 |
| `FGUIPanelCodeGen` | UI 面板代码生成 |

**功能：**
- 导出 FGUI 组件及其依赖资源
- 检查无效引用和重复图片
- 自动生成 UI 面板绑定代码

#### 2.2 UI 预览编辑器
- `FGUIPanelPreviewEditor`: UI 面板预览

### 3. 代码生成工具 (Tool/AutoCreate)

| 类 | 功能 |
|----|------|
| `AutoCreate` | 自动生成脚本 |
| `AutoCreate.AutoBindingCapabilityScript()` | 扫描能力系统并生成 `AllCapabilitys.cs` 注册表 |
| `CreateFiles` | 文件创建工具 |
| `GamePlayAssembly` | 游戏程序集管理 |

### 4. 数据库工具 (EditorDatabase)

| 类 | 功能 |
|----|------|
| `DynamicAssemblyBuilder` | 动态程序集构建 |
| `EventBindEditor` | 事件绑定编辑器 |

### 5. 实用工具

#### 5.1 通用工具
| 类 | 功能 |
|----|------|
| `ToolMenu` | 工具菜单入口 |
| `GamePathData` | 游戏路径数据 |
| `EditorPrefs` | 编辑器偏好设置 |
| `TypeNameHelper` | 类型名称帮助 |
| `OpFile` | 文件操作工具 |
| `PictureDispose` | 图片处理工具 |

#### 5.2 Shell 工具
| 类 | 功能 |
|----|------|
| `ShellHelper` | Shell 命令执行 |
| `Git` | Git 操作封装 |

#### 5.3 C# 项目工具
| 类 | 功能 |
|----|------|
| `CSharpProjectHelper` | C# 项目辅助 |
| `ConsoleCSharp` | C# 控制台执行 |
| `CSharpRunner` | C# 代码运行器 |

### 6. GUI 扩展 (GUI)

| 类 | 功能 |
|----|------|
| `EditorGUIHelper` | GUI 辅助工具 |
| `EditorStylesHelper` | 编辑器样式 |
| `ColorScope` / `LabelWidthScope` / `FieldWidthScope` | GUI 作用域 |
| `RichSearchWindow` | 富文本搜索窗口 |
| `ToolbarExtensions` | 工具栏扩展 |

### 7. 虚拟对话框 (VirtualDialog)

| 类 | 功能 |
|----|------|
| `VirtualDialog` | 虚拟对话框基类 |
| `VirtualBaseDialog` | 基础对话框实现 |
| `VirtualDialogContainer` | 对话框容器 |
| `MouseEventHelper` | 鼠标事件辅助 |

### 8. 宏定义工具 (Utils)

| 类 | 功能 |
|----|------|
| `Macro` | 宏定义管理 |
| `MacroDefineHelper` | 宏定义帮助类 |

### 9. YooAsset 扩展

| 类 | 功能 |
|----|------|
| `YooAssetExpand` | YooAsset 扩展功能 |
| `YooAssetPath` | YooAsset 路径管理 |

---

## 三、框架特点总结

### 3.1 架构优势

1. **数据驱动架构**
   - 数据与逻辑分离
   - 高性能缓存友好

2. **模块化设计**
   - 各系统独立运作
   - 通过事件和接口通信
   - 易于扩展和维护

3. **内存管理**
   - 多层次对象池（引用池、对象池、GameObject 池）
   - 自动内存回收
   - 引用计数管理资源生命周期

4. **异步编程**
   - 基于 UniTask 的异步支持
   - 取消令牌支持
   - 零分配异步操作

### 3.2 性能优化

- 同一块内的**组件数据按列连续存放**，能力系统只遍历声明了该能力的布局中的就绪行。
- **对象池**: 减少 GC 压力
- **延迟释放**: 避免频繁加载卸载资源
- **优先队列**: 高效的定时器调度

### 3.3 开发效率

- **代码生成**: 自动生成重复性代码
- **可视化工具**: 实时查看实体结构
- **调试支持**: 丰富的调试和性能分析工具
- **编辑器扩展**: 集成到 Unity Editor 的工作流

---

## 四、技术栈

| 技术 | 用途 |
|------|------|
| Unity | 游戏引擎 |
| UniTask | 异步编程 |
| FairyGUI | UI 框架 |
| YooAsset | 资源管理 |
| Odin Inspector | 编辑器扩展 |

---

## 五、目录结构

```
Assets/3rd/UnityGXGameFrame/
├── Editor/                          # 编辑器工具
│   ├── Customize/                   # 自定义编辑器
│   ├── EditorDatabase/              # 编辑器数据库
│   ├── EditorFrame/                 # 编辑器框架
│   ├── GUI/                         # GUI 扩展
│   ├── Tool/                        # 工具集合
│   │   ├── EnitiyGraph/             # 实体可视化
│   │   ├── Graph/                   # 通用图形工具
│   │   └── ShellHelper/             # Shell 工具
│   ├── UI/                          # UI 工具
│   ├── Utils/                       # 工具类
│   ├── VirtualDialog/               # 虚拟对话框
│   └── YooAssetExpand/              # YooAsset 扩展
│
└── Runtime/                         # 运行时框架
    ├── Arena/                       # 竞技场/战斗场景
    ├── Assets/                      # 资源管理
    ├── Config/                      # 配置管理
    ├── Core/                        # 核心内容
    ├── DataStructure/               # 数据结构
    ├── Debug/                       # 调试工具
    ├── EventPool/                   # 事件池
    ├── EXFGUI/                      # FGUI 扩展
    ├── Expand/                      # 扩展方法
    ├── FSM/                         # 状态机
    ├── GameObjectProxy/             # GameObject 代理
    ├── GeneralComponent/            # 通用组件
    ├── GOAP/                        # GOAP AI
    ├── InspectorEditor/             # 运行时检查器
    ├── ObjectPool/                  # 对象池
    ├── ReferencePool/               # 引用池
    ├── Task/                        # 任务系统
    └── Timer/                       # 定时器系统
```

---

## 六、总结

GameFrame 是一个功能完善、架构清晰的 Unity 游戏框架，提供了从资源管理、实体系统、UI 系统到 AI 系统的完整解决方案。数据驱动架构设计兼顾了性能和灵活性，配套的编辑器工具也大大提高了开发效率。适合用于中大型游戏项目的开发(毕竟小游戏不需要框架~)。


 

