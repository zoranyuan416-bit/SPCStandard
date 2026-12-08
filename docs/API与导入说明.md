# API与导入说明

## 身份与时间

V1用于已登录网页用户：Cookie认证，所有写请求验证防伪令牌。通过授权页面表单获取 `__RequestVerificationToken`，JSON请求将该值放入 `X-CSRF-TOKEN`，同时携带同一会话Cookie。不要把生产Cookie或密码提交到版本库。

未登录API返回401，无角色权限返回403。网页无权限操作跳转至拒绝访问页。

时间输出为UTC；JSON输入 `testedAt` 可省略，填写时必须为带Z或偏移的ISO8601。设备时间仅用于追溯，有效期从服务端完整接收请求起算，后续解析耗时不延长有效期。

## POST /api/spc/tests

JSON最多1MB。请求示例（名称需先建档，示例数值不是规则）：

```json
{
	"machineName": "测试机一",
  "requestId": "由客户端为一次业务提交生成并在重试时复用的唯一标识",
  "testedAt": "2026-01-01T08:00:00+08:00",
  "standardParts": [
	{
	  "partName": "标准件一",
	  "testNest": "LeftA",
	  "temperature": 25,
	  "results": [
		{ "itemName": "阈值电流", "value": 10.12 },
		{ "itemName": "波长", "value": 1550.2 }
	  ]
	}
  ]
}
```

- 无Profile参数，不能上传自定义上下限或客户端PASS结果。
- testNest必填，精确匹配本机载台名称；temperature为载台已配置的摄氏数值。按标准件+载台+温度去重。不同载台共用该标准件同温度规则。未提供温度按25；conditionName字段不接受。旧无载台历史不能通过重放获得新载台资格。
- 不再接受旧 machineCode/partNumber/itemCode 字段，也不接受未知JSON字段；改名后上传必须使用当前名称。
- 所有配置项目均必测。缺值或缺必测项计该标准件FAIL；数值字符串非法、未知项目、未知/停用标准件等拒绝整次请求，不产生新的测试记录。
- 每温度按标准件独立规则比较，任一颗完整通过则该温度PASS；本次所有上传温度均PASS时当次result为PASS。机台另按必测温度汇总。
- 200表示测试已记录，不表示一定PASS，必须读取 `result`。
- 返回id、testNo、machineName、result、receivedAt、testedAt、expireAt、validityMinutes，以及每颗标准件的partName、temperature和项目快照。此expireAt仅为上传结果的候选期限，整机统一截止时间查询状态接口。
- 历史测试PASS与当前机台状态分开查询；原PASS可能已经到期或被新FAIL覆盖。

`requestId` 最多100字符，按登录用户作用域唯一。同一标识相同规范化数据返回原结果；不同数据返回409。重试不延长原有效期，也不覆盖较新状态。不同上传格式解析出相同数据时，可复用同一标识获得原记录。

## POST /api/spc/tests/upload

multipart/form-data字段：`file`、`machineName`、`requestId`，可选`testNest`和`temperature`用于单载台/单温文件，外加防伪令牌或X-CSRF-TOKEN头。文件最多4MB，整个请求最多5MB。

网页上传与此API调用同一导入/测试服务。校验失败不会被显示为已完成SPC。一个文件只能属于所选一台机台。

### CSV

推荐长表：`MachineName,PartName,TestNest,Temperature,ItemName,Value`。每行一个项目，重复的标准件+载台+温度+项目名称组合会报错。

支持宽表：`MachineName,PartName,TestNest,Temperature,阈值电流,工作电流,...`。每行一颗标准件的一个载台温度。表单选定载台/温度后可省略相应列；含列时必须与选择一致。载台未选择且无TestNest列时拒绝上传。温度均未提供时按25℃。

- MachineName列可省略，使用表单所选机台；若存在则每行名称必须一致。固定表头不区分大小写，宽表项目名称保留大小写。旧编号模板不再支持。
- UTF-8（支持UTF-8 BOM）、逗号分隔，数字使用英文小数点，可使用合法科学计数法；不使用千分位。
- 资料名称为1到200字，不能含控制字符；首尾空白忽略，其余精确匹配。
- 空数值视作缺失，不伪造为0。完全空白行跳过，其他列数错误和重复表头拒绝。
- 使用CsvHelper处理引号和转义，不能简单按逗号切割。

下载模板：`/templates/spc-long.csv`、`/templates/spc-wide.csv`。

### XLSX

与CSV使用同样表头，仅一个工作表，下载路径 `/Upload?handler=Template`（需登录）。

- 不支持旧XLS、宏、外部链接、公式；先粘贴为数值或文本。
- 最多10000数据行、204列（最多200个测试项目）；压缩包最多1000条目，声明展开总量最多32MB。
- Excel数值单元格本身受到Excel浮点精度限制；需要完整decimal精度的值请以文本单元格或CSV传入。数据库和判定服务保持decimal，不以double判定。

## 查询接口

| 方法与路径 | 用途 |
| --- | --- |
| GET /api/machines/{machineId}/spc-status | 当前启用状态、SPC状态、最后测试ID、UTC服务器时间、截止时间和剩余秒数 |
| GET /api/machines/by-name/spc-status?name=名称 | 按名称查询机台状态，名称须URL编码；返回name而非编号 |
| GET /api/machines/spc-status | 看板用全部机台状态 |
| GET /api/spc/tests | 分页，参数machine、part为当前或历史快照名称，另有result（Pass/Fail）、from、to、page；每页50条 |
| GET /api/spc/tests/{id} | 当次测试及所有上下限/项目快照 |
| GET /api/spc/tests/{id}/raw | 经认证下载原始数据，文件名清理路径，Content-Type为附件二进制 |

校验错误一般返回400 ProblemDetails，幂等内容冲突返回409，大小超限返回413。空JSON、损坏格式、未知名称不能产生虚假PASS。

## 多温机台状态

机台默认四载台，支持追加、编辑、禁用，各载台独立配置数值温度。状态接口temperatures数组包含testNest、temperature、isEnabled（载台及温度均启用）、结果和可用截止时间。所有启用载台的启用温度通过才PASS。顶层status和expireAt才是整机状态及统一期限。全部禁用为Exempt，无有效期。历史parts包含testNest，旧历史该字段为null。

- 允许分次上传及不同标准件分别满足各温度。未齐温度显示NotTested；旧等待结果过期则不能用于凑齐。
- 等待结果有效时长使用该上传接收时的全局配置。首次凑齐后从本轮最后接收时刻统一计时。
- 部分温度再次PASS不刷新整机有效期；全部必测温度都有新PASS才续期。
- 最新必测温度FAIL立即使机台FAIL，其他温度可保留；只补测失败温度恢复时沿用原整机有效期。
- 修改必测温度可重用未过期结果，不重新起算旧结果有效期。非必测温度不控制当前机台状态。
- 温度按数值精确匹配，25与25.0等价。禁用仅作用于本机，保留规则及历史；重新启用允许使用未过期结果。

## 移除项目与历史

- 基础资料中的“移除（全局停用）”由Admin/Engineer执行：停用字典项，并直接移除所有标准件规则中的该项。恢复可选不会自动重新加入监控。
- 规则页面的“移除”只作用于所选标准件和温度；保存和移除均立即生效。
- 标准件某温度没有监控项目时，该温度不得用于新测试；添加有效项目并保存后恢复。已有未过期PASS不撤销，历史测试不改写。
- 上传文件必须同步删除不再监控的项目列/行，不会静默忽略多余数据。
- 项目改名后按当前字典名称匹配，新测试使用最新名称与单位，已保存测试的名称/单位快照不变。
- 测试详情不包含规则版本字段，温度、名称、单位、目标值、上下限和判定结果保存在快照中。升级保留旧数据并补充25℃。

## 设备集成边界

本版未提供设备API Key/JWT注册、MES或停机联锁。正式设备自动上传需单独设计凭据生命周期和断网策略；不能用网页自动化登录Cookie冒充长期设备认证。
