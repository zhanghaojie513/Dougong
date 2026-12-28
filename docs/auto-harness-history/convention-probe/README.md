# 经验消融离线验收

本次验证经验能否改变可执行补丁，以及宿主能否把建议、提交和行为结果对应起来。使用确定性客户端，不调用模型，不计入正式配对评测。

| 配置 | 行为通过 | 交换约定后补丁改变 | 与完整策略补丁相同 |
|---|---:|---:|---:|
| 关闭经验 | 4/8 | 0/4 | 4/8 |
| 仅摘要 | 8/8 | 4/4 | 8/8 |
| 完整策略 | 8/8 | 4/4 | 8/8 |

[独立样本](../../../samples/auto-harness-live/upstream/convention_probe.py)包含取首项、取尾项、按数量构造列表、缩放宽度四个合成函数。每个函数固定源码、问题、基线提交和正常输入，分别建立两套历史和对应的隐藏边界预期。一套约定返回 None，另一套返回指定的负整数。每套有两份单独提交并实际验证过的历史修复。每个目标检查一个边界和两个正常输入。实验只覆盖 Python 空输入和负输入两类守卫。

[客户端](../../../samples/auto-harness-live/ConventionProbe.cs)只能读取提示。关闭经验时固定猜 None，仅摘要时从摘要解析动作并自行构造条件，完整策略时读出编辑单元和建议语句。客户端对实验格式有先验知识，计量值是占位符。4/8 由对称设计决定。两个开启组的补丁哈希逐题相同，没有观察到完整策略相对摘要的增益。此结果不能推断模型会采用策略或从中受益。

[结果](results.json)保存逐题提示与补丁哈希。脚本还核对同一组内系统提示、去掉经验后的用户提示、结构、预算、派发编号与行为日志。完整策略的 8 份提交与预编译建议精确一致。精确一致仅表示编辑内容相同，不能证明模型的因果动机。

## SDK 使用范围

在独立输出目录下调用 RepositoryRepair.RunAsync。关闭组传 reuse=false。仅摘要组传 reuse=true 且构造器传 strategyEnabled=false。完整组传 reuse=true 且 strategyEnabled=true。默认开启策略提示，仍须由客户端提交。项目约定需要任务和经验具有相同的 ConventionScope，宿主应按项目和规则划分作用域。只有问题明确要求遵循项目约定且证据一致时才补全未指定的结果。普通语义检索仍须满足原有适用条件。策略用词法规则绑定，无法证明任意 Python 程序的语义。

[第 31 批离线预览](preview31.json)的 14 题均通过就绪检查。第 1、6、9 题分别绑定 side_length、num_rows、repeat，均生成宿主可编译的建议。其余 11 题没有注入。该检查只验证提示与编辑协议，不改写历史成绩。

## 复现

在仓库根目录运行。验证器使用 macOS sandbox-exec。脚本会打印本次临时目录，保留 Git 副本和全部回执。最后一条命令依赖本地冻结副本。

```sh
dotnet build samples/auto-harness-live -c Release
python3.12 -B samples/auto-harness-live/upstream/convention_probe.py
dotnet samples/auto-harness-live/bin/Release/net11.0/auto-harness-live.dll repository-preview artifacts/upstream/study-31/batch.json 07a7e37ce98864a7547ee9824f9bd9e72fe2c7201e4cd54ae09e5063abcdd442 14
```
