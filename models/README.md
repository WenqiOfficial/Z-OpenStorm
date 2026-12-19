# 为显卡制作模型

![2080 Ti 正面](front.png)

在「设置 → 设备与诊断 → 导入 3D 模型」选择单个 GLB。程序校验当前显卡的 PCI 编号、文件和网格，再将结果保存到 `%LOCALAPPDATA%\Z-OpenStorm\Models`。同一型号的导入会覆盖上一次导入，选择「恢复内置模型」可移除本地覆盖。

## 提交到 GitHub

1. 从 [2080 Ti 示例](10DE-1E07-19DA-2513.glb) 或自己的模型开始。按下表给部件命名，应用旋转、缩放和父级变换。风扇轴心使用局部原点。
2. 在 GLB 的 `asset.extras.openStorm` 写入下方对象。依次填写厂商、设备、子系统厂商和子系统设备编号，各用 4 位大写十六进制数。
3. 文件命名为 `<board>.glb`，放在 `models/`，提交 PR 时注明型号、素材来源、再分发许可及已核对的风扇和灯区。Visual Studio 构建时会自动收集 GLB。

```json
{ "version": 1, "board": "10DE-1E07-19DA-2513" }
```

## GLB 约定 v1

采用 glTF 2.0 单场景、自包含 BIN，坐标单位为米。卡身居中，长度沿 X，挡板朝 −X，侧标朝 +Y，主风扇朝 +Z。建议展示长度约 0.30 m。节点平铺，每个节点有名称、mesh 和可选的 translation。名称用点分隔，首段决定部件行为。

| 节点名称 | 行为 |
| --- | --- |
| `rotor.1.left`、`rotor.2.center` | 第二段指定 RPM 通道 1 或 2，绕局部 Z 轴转动，translation.z 区分正反面 |
| `logo`、`bezel` | 侧标与可选的灯罩反光面。灯区 0 的流动效果沿每个节点的 X 轴展开 |
| `ring.left`、`ring.right` | 灯区 1 的环形动画。每个灯圈单独一个节点，沿 XY 平面围绕节点包围盒中心运动 |
| `backplate`、`pcb`、`die` | 背板、板身和核心依次分离，核心移至前景 |
| `cooler`、`shroud` | 散热器与外壳向正面移出 |
| 其他 | 随整卡运动 |

每个文件最多 16 MiB、128 个节点、128 个 mesh、512 个图元、20 万个三角形。使用 TRIANGLES、float32 VEC3 POSITION，索引可省略或使用 uint16、uint32。支持交错顶点。实时渲染采用面法线、双面、基础色、金属度和粗糙度。贴图、骨骼、稀疏访问器和节点层级在 v1 范围之外。控制器身份和写入权限由硬件后端独立判断。

## 2080 Ti 至尊 Plus OC

[建模源稿](build_2080ti.py) 用 Python 3.11、NumPy 和 xatlas 0.0.11 生成网格与 UV。运行 `python models/build_2080ti.py` 会重建同目录的 GLB。样例是按外形制作的原创示意模型，风扇通道分配、内部布局和待机灯位均为视觉近似。

[Arachne](https://github.com/AvroraCL/arachne) 可用于编辑命名材质槽。导出后保留板卡标记、部件名称和转轴。可选用其 [CLI](https://github.com/AvroraCL/arachne/blob/main/docs/cli-modeling.md) 检查材质引用。内置模型在 0.3.4 版中通过检查，14 个材质槽均有图元引用。

```powershell
arachne part check-materials --glb models/10DE-1E07-19DA-2513.glb --json
```

| 侧标 | 背板 | 性能 |
| --- | --- | --- |
| ![侧标](side.png) | ![灯圈](rear.png) | ![拆解](exploded.png) |
