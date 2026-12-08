# Copilot Instructions

## 项目指南
- SPCStandard 项目业务设计：机台不绑定 SPC Profile，机台仅上传标准件测试数据；一次上传中任意一颗标准件完整 PASS，则该机台 SPC 为 PASS。每颗标准件的项目上下限由工程师手工录入。最新完整测试 FAIL 立即使机台 FAIL；有效期从服务器接收上传时间计算；标准件报废或规则换版不撤销原有未过期 PASS。V1 为单现场内部使用，不做客户账号数据隔离。
- SPCStandard 机台默认 LeftA、LeftB、RightA、RightB 四载台，可追加编辑禁用，每载台独立温度；全部启用载台温度均 PASS 才机台 PASS。旧无载台历史保留但不继承资格，新上传必填 TestNest。XML 从网页配置 UNC 目录顶层自动采集，已有文件全部处理，成功/失败分目录归档。Teststation 匹配机台名称，Serialnumber 匹配标准件名称，Data Name 精确匹配已配置规则；endDateTime 按服务器本地时区作为测试及有效期起点，过期 XML 只存历史。
