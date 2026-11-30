/* ==========================================================================
   知行测评 · 校验错误字段名词表
   --------------------------------------------------------------------------
   服务端报校验失败时，字段名放在 ProblemDetails 的 `errors` 里，键是
   C# 属性名（`Count`、`DifficultyTagId`……）。直接甩给用户看是英文的，
   等于没提示——这里翻成中文。

   这张表是**前后端共用的词表**：后端 `Exam.Application` 的校验器与请求 DTO
   决定会报出哪些字段名，`scripts/check-validation-field-labels.py` 盯着两边
   对齐（缺一个、或多一个陈旧条目，CI 都会红）。

   改这张表要连带改后端能报出的字段名，两边一起动。
   ========================================================================== */

/** 字段名 → 界面上显示的中文。 */
export const VALIDATION_FIELD_LABELS: Readonly<Record<string, string>> = Object.freeze({
  ActionType: "处置动作",
  AssigneeId: "指派阅卷人",
  AttemptId: "作答会话",
  CloseAt: "关闭时间",
  Code: "编码",
  Comment: "评语",
  Confirm: "确认",
  Content: "内容",
  ContentType: "内容类型",
  Count: "生成数量",
  CurrentPassword: "当前密码",
  DefaultScore: "默认分值",
  Description: "说明",
  DifficultyTagId: "难度",
  DisplayName: "姓名",
  DurationMinutes: "时长（分钟）",
  Email: "邮箱",
  ExamSessionId: "考试场次",
  FileContent: "文件内容",
  FileName: "文件名",
  Group: "标签维度",
  Id: "编号",
  IncludeAttemptIds: "作答会话",
  Input: "输入",
  Items: "题位",
  Kind: "类别",
  Mapping: "列映射",
  MaxCount: "数量上限",
  MistakeResolutionPolicy: "错题处理策略",
  Name: "名称",
  NewPassword: "新密码",
  OpenAt: "开放时间",
  PaperId: "试卷",
  ParticipantMode: "考生范围",
  ParticipantTagIds: "组织标签",
  Password: "密码",
  PermissionCodes: "权限点",
  Phone: "手机号",
  Prompt: "出题要求",
  Provider: "AI 供应商",
  QuestionId: "题目",
  QuestionIds: "题目",
  RawRefreshToken: "刷新令牌",
  RoleId: "角色",
  RoleIds: "角色",
  Rules: "组卷规则",
  Scope: "范围",
  Seed: "随机种子",
  SessionSeed: "会话种子",
  Status: "状态",
  Stem: "题干",
  StudentKey: "学生标识",
  TagIds: "标签",
  TargetStatus: "目标状态",
  TargetTotalScore: "目标总分",
  TaskId: "阅卷任务",
  TaskIds: "阅卷任务",
  Title: "标题",
  Type: "题型",
  UserId: "用户",
  UserIds: "用户",
  Username: "用户名",
});
