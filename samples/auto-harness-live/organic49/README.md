# 消息参数实验

这是独立宿主样例。SDK 的 RepositoryColumnLearner 只负责从已验证的对齐序列中归纳复制关系。它不会修改仓库、证明输入可靠或自动激活策略。样例不执行第三方仓库代码。

从仓库根目录构建，在 Python 3.12 环境安装 polib==1.2.0、babel==2.19.0。按报告清单将对应 Git 仓库放在 artifacts/transfer49/repos/owner--repo，origin 使用 https://github.com/owner/repo.git，需有对应提交和目录文件。也支持读取本机 transfer47/repos 下的已有克隆。

```sh
dotnet build samples/auto-harness-live -c Release --no-restore
cd samples/auto-harness-live/organic49
python3.12 -B -m unittest test_organic
python3.12 -B review.py
```

review.py 用公开摘要、Git 文件和本地搜索复核输入、正常消息及可解性。模型原始回执、启动锁、任务正文及训练序列只在原实验机 artifacts/transfer49 下。原机用以下命令比对请求指纹、回执、各代预测、序列化检查与成绩，要求二进制与封存时完全相同。

```sh
python3.12 -B trial.py audit
python3.12 -B extend.py audit
```

采集入口为 catalog.py（PO，指定 owner--repo）、mine.py（sources.txt 已检出的 JSON）、cloud.py（Nextcloud JSON）。旧版 PO 可传固定提交给 catalog.scan。verify.py 从本机候选生成任务，trial.py run 和 extend.py run 会实际派发请求，仅供独立新实验目录使用。封存文件不能覆盖。所有自动修改都在内存副本中完成。

finite.unique_verified 只处理有限候选集。搜索空间是否覆盖所有合理解、验证器是否独立、未覆盖情况是否可接受，仍取决于宿主。输出只能作为已知契约下的候选。
