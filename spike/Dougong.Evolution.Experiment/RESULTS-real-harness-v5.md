# batch-v5：输入/开销修复完成，建议在评测前被拒绝

这是[batch-v4](RESULTS-real-harness-v4.md)之后**唯一追加的有界批次**，不是补跑或替代。v4已有真实质量增幅+0.25，但token比1.2952超出1.25上限，保持NoImprovement。

本批修复了实现层问题：

- 合同审查只接收catalog原始行为合同，修复任务附加的执行说明不再作为源码义务。
- gap/uncertain缺evidence时仅规范为负向空列表；不补引文，不改成covered。covered仍须真实代码引用/行号，义务ID完整且唯一。
- 执行策略不再整段重复到全部工具；verify/submit保留流程说明，编辑工具保留编辑锁。实际门禁不变。

24历史控制、已有70工具控制和3项新增控制全部通过，构建零警告错误。真实清单合同的义务数从混合输入8项恢复为原始行为3项。描述字符总量减少只作离线检查，**没有本批实际任务token收益可宣称**。原提示词、原行为案例、成功阈值、420秒/总12次模型调用、build2/public2、质量增幅0.05、逐题不退步、时间1.5/token1.25门槛不变。

本批[协议](real-harness/PLAN-v5.md)在提供方调用前冻结。一次真实建议选择了允许的`source-validation-contract-v3`，但将manifest-snapshot、terminal-margin列为失败来源；这两题在上一批原版/候选中都实际通过。模型还把反馈字符串中的空失败列表误读为“没有检查证据”，与Passed=true不符。

引用校验拒绝建议，记录`No supported grounded structural candidate`。**没有手改来源ID、重新生成、导入候选或启动新任务。** Engine未启动，因此没有SDK评测Outcome可报告，不能称为候选质量失败或同配置配对完成。一次建议HTTP200/end_turn、实际用量 **15,119 token**，金额未知。

隔离库只有原版Revision1，未晋级；保留题未使用，全局claim不存在。新增实现虽然通过控制检查，尚未取得本批真实配对效果证据。后续需把“失败依据”和“保护的成功案例”分成明确字段，并消除“空失败列表=未验证”的歧义；本批结果不改变，也不再追加批次直到选出赢家。

完整原始建议 (`../../artifacts/auto-harness-real/batch-v5/20261210-072924-run-ec5aaece/optimizer/response.txt`)、拒绝记录 (`../../artifacts/auto-harness-real/batch-v5/20261210-072924-run-ec5aaece/optimizer/candidate-rejected.json`)、只读拒绝审计 (`../../artifacts/auto-harness-real/batch-v5/20261210-072924-run-ec5aaece/audit.json`)和plan/source/binary快照已保存。审计为批后读证据回执，不是补造运行时结果：`python3 spike/Dougong.Evolution.Experiment/real-harness/audit-v5.py`。
