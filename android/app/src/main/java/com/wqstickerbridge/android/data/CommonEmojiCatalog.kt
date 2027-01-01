package com.wqstickerbridge.android.data

data class EmojiEntry(
    val glyph: String,
    val name: String,
    val category: String,
    val keywords: String
)

/**
 * Exact 143 common emojis mirrored from Desktop CommonEmojiCatalog.cs (including 🐔 and ㊗️).
 */
object CommonEmojiCatalog {
    val categories = listOf("全部", "最近", "表情", "手势", "氛围", "动物食物", "日常")

    val all: List<EmojiEntry> = listOf(
        // 表情
        EmojiEntry("😂", "笑哭", "表情", "xiao ku haha 搞笑 哈哈 lol"),
        EmojiEntry("🤣", "笑得满地打滚", "表情", "xiao haha 爆笑 哈哈 rofl"),
        EmojiEntry("😅", "流汗笑", "表情", "han 尴尬 苦笑 汗颜"),
        EmojiEntry("😊", "微笑", "表情", "wei xiao 开心 礼貌 笑"),
        EmojiEntry("😁", "露齿笑", "表情", "xiao 嘻嘻 开心"),
        EmojiEntry("😆", "眯眼大笑", "表情", "xiao 哈哈 开心"),
        EmojiEntry("😉", "眨眼", "表情", "wink 俏皮 暗示"),
        EmojiEntry("😋", "馋嘴", "表情", "好吃 美味 吐舌 馋"),
        EmojiEntry("😎", "墨镜酷", "表情", "ku 帅 酷 cool 厉害"),
        EmojiEntry("😍", "花痴", "表情", "ai 喜欢 爱慕 星星眼"),
        EmojiEntry("🥰", "满心欢喜", "表情", "ai 爱心 甜蜜 喜欢"),
        EmojiEntry("😘", "飞吻", "表情", "qin 亲亲 么么哒 kiss"),
        EmojiEntry("🥳", "庆祝", "表情", "party 派对 生日 恭喜"),
        EmojiEntry("🤩", "星星眼", "表情", "崇拜 哇 厉害 惊艳"),
        EmojiEntry("🥹", "含泪感动", "表情", "gan dong 委屈 感动 谢谢"),
        EmojiEntry("🥺", "恳求大眼", "表情", "可怜 求求 拜托 委屈"),
        EmojiEntry("😭", "大哭", "表情", "ku 泪奔 破防 呜呜 cry"),
        EmojiEntry("😢", "流泪", "表情", "ku 难过 伤心 哭"),
        EmojiEntry("😤", "傲娇喷气", "表情", "生气 哼 得意 气呼呼"),
        EmojiEntry("😡", "愤怒", "表情", "sheng qi 骂人 怒 火大 angry"),
        EmojiEntry("🤬", "爆粗口", "表情", "骂人 生气 怒"),
        EmojiEntry("😱", "吓呆", "表情", "xia 震惊 尖叫 恐怖 omg"),
        EmojiEntry("😳", "脸红惊讶", "表情", "害羞 社死 惊讶"),
        EmojiEntry("🤯", "大脑爆炸", "表情", "震惊 炸裂 离谱 mindblown"),
        EmojiEntry("🥵", "热化了", "表情", "re 好热 发烧 脸红"),
        EmojiEntry("🥶", "冻僵了", "表情", "leng 好冷 冰冻 凉凉"),
        EmojiEntry("🤔", "思考", "表情", "si kao 疑问 琢磨 hmm"),
        EmojiEntry("🤨", "挑眉怀疑", "表情", "怀疑 地铁老人 就这"),
        EmojiEntry("🙄", "翻白眼", "表情", "无语 嫌弃 白眼"),
        EmojiEntry("😑", "面无表情", "表情", "无语 麻了 沉默"),
        EmojiEntry("😐", "冷漠", "表情", "无语 淡定 嗯"),
        EmojiEntry("😶", "沉默无言", "表情", "闭嘴 无语 沉默"),
        EmojiEntry("😏", "坏笑", "表情", "得意 懂的都懂 滑稽"),
        EmojiEntry("😒", "不爽", "表情", "嫌弃 切 不屑"),
        EmojiEntry("🙃", "倒微笑", "表情", "呵呵 微笑 阴阳怪气 崩溃"),
        EmojiEntry("🫠", "融化", "表情", "社死 尴尬 算了 摆烂"),
        EmojiEntry("🫡", "敬礼", "表情", "收到 好的 明白 致敬 salute"),
        EmojiEntry("🤭", "偷笑", "表情", "捂嘴 嘻嘻 吃瓜"),
        EmojiEntry("🤫", "嘘保密", "表情", "小声 别说 保密"),
        EmojiEntry("🫣", "偷看", "表情", "害羞 暗中观察 窥屏"),
        EmojiEntry("😴", "睡觉", "表情", "shui 困 晚安 zzz"),
        EmojiEntry("🥱", "打哈欠", "表情", "困 无聊 累了"),
        EmojiEntry("🤤", "流口水", "表情", "馋 好吃 想要"),
        EmojiEntry("🤮", "呕吐", "表情", "tu 恶心 吐了"),
        EmojiEntry("🤢", "恶心", "表情", "不舒服 晕"),
        EmojiEntry("🤒", "生病发烧", "表情", "生病 感冒 难受"),
        EmojiEntry("😵‍💫", "头晕目眩", "表情", "yun 晕了 懵了"),
        EmojiEntry("🤡", "小丑", "表情", "xiao chou 小丑竟是我自己 clown"),
        EmojiEntry("👻", "幽灵", "表情", "gui 鬼 可爱 调皮"),
        EmojiEntry("💀", "骷髅", "表情", "死了 笑死 离谱 完蛋 dead"),
        EmojiEntry("💩", "便便", "表情", "shi 屎 搞笑"),

        // 手势
        EmojiEntry("👍", "点赞", "手势", "zan 棒 好的 厉害 牛 ok"),
        EmojiEntry("👎", "踩", "手势", "差评 不行 弱"),
        EmojiEntry("👌", "OK", "手势", "ok 好的 没问题 可以"),
        EmojiEntry("👏", "鼓掌", "手势", "掌声 厉害 恭喜 啪啪"),
        EmojiEntry("🙌", "举手欢呼", "手势", "万岁 开心 耶"),
        EmojiEntry("🙏", "双手合十", "手势", "拜托 谢谢 祈祷 感恩 辛苦"),
        EmojiEntry("🤝", "握手", "手势", "合作 成交 同意 感谢"),
        EmojiEntry("✌️", "耶胜利", "手势", "ye 剪刀手 胜利 开心"),
        EmojiEntry("🤞", "祝好运", "手势", "祈祷 好运 拜托"),
        EmojiEntry("🫶", "比心", "手势", "bi xin 爱心 谢谢 喜欢"),
        EmojiEntry("🫰", "手指比心", "手势", "bi xin 钱 喜欢"),
        EmojiEntry("💪", "加油肌肉", "手势", "jia you 强 努力 冲"),
        EmojiEntry("👊", "碰拳", "手势", "加油 兄弟 打拳"),
        EmojiEntry("🤙", "666打电话", "手势", "666 牛 联系"),
        EmojiEntry("👋", "挥手再见", "手势", "hi hello 拜拜 你好 再见"),
        EmojiEntry("🤚", "停一下", "手势", "等等 停 举手"),
        EmojiEntry("✍️", "记笔记", "手势", "写字 记录 学习"),
        EmojiEntry("👀", "暗中观察", "手势", "kan 吃瓜 看看 眼睛 围观"),
        EmojiEntry("🙋", "举手提问", "手势", "我来 举手 报到"),
        EmojiEntry("🤦", "捂脸", "手势", "wu lian 无奈 崩溃 丢人"),
        EmojiEntry("🤷", "摊手无奈", "手势", "不知道 没办法 随便"),
        EmojiEntry("🙇", "鞠躬道歉", "手势", "对不起 感谢 拜托 抱歉"),

        // 氛围
        EmojiEntry("❤️", "红心", "氛围", "xin 爱 喜欢 爱心 love"),
        EmojiEntry("🧡", "橙心", "氛围", "xin 温暖 爱心"),
        EmojiEntry("💛", "黄心", "氛围", "xin 友谊 爱心"),
        EmojiEntry("💚", "绿心", "氛围", "xin 微信 爱心"),
        EmojiEntry("💙", "蓝心", "氛围", "xin qq 爱心"),
        EmojiEntry("💜", "紫心", "氛围", "xin 爱心"),
        EmojiEntry("🖤", "黑心", "氛围", "xin 酷 暗黑"),
        EmojiEntry("🤍", "白心", "氛围", "xin 纯洁 爱心"),
        EmojiEntry("💔", "心碎", "氛围", "难过 扎心 伤心"),
        EmojiEntry("❤️‍🔥", "燃烧的心", "氛围", "热血 激情 超级爱"),
        EmojiEntry("💯", "满分", "氛围", "100 完美 同意 必须"),
        EmojiEntry("✨", "闪耀星星", "氛围", "liang 精致 好看 闪亮"),
        EmojiEntry("🔥", "火爆", "氛围", "huo 燃 热门 厉害 fire"),
        EmojiEntry("💥", "爆炸", "氛围", "boom 炸裂 震撼"),
        EmojiEntry("⚡", "闪电", "氛围", "kuai 效率 速度 冲"),
        EmojiEntry("🎉", "拉花庆祝", "氛围", "gong xi 恭喜 撒花 派对"),
        EmojiEntry("🎊", "彩球庆祝", "氛围", "庆祝 开心 节日"),
        EmojiEntry("㊗️", "祝贺", "氛围", "zhu zhu he 祝 恭喜 祝福 庆祝 节日 新年 喜庆"),
        EmojiEntry("🏆", "奖杯", "氛围", "第一 冠军 厉害 牛"),
        EmojiEntry("🎁", "礼物", "氛围", "生日 福利 惊喜"),
        EmojiEntry("🌹", "玫瑰花", "氛围", "hua 浪漫 谢谢 鲜花"),
        EmojiEntry("💐", "花束", "氛围", "hua 祝福 感谢"),
        EmojiEntry("💢", "怒气符号", "氛围", "生气 烦躁"),
        EmojiEntry("💤", "睡觉符号", "氛围", "困 晚安 睡了"),
        EmojiEntry("💬", "对话气泡", "氛围", "聊天 消息"),

        // 动物食物
        EmojiEntry("🐶", "狗头", "动物食物", "gou doge 狗 滑稽 旺"),
        EmojiEntry("🐱", "猫咪", "动物食物", "mao 猫咪 可爱 喵"),
        EmojiEntry("🐼", "熊猫", "动物食物", "xiong mao 国宝 可爱"),
        EmojiEntry("🐷", "猪头", "动物食物", "zhu 猪 可爱 笨"),
        EmojiEntry("🐸", "青蛙", "动物食物", "wa 蛙 佩佩 搞笑"),
        EmojiEntry("🐵", "猴子", "动物食物", "hou 猴 调皮"),
        EmojiEntry("🐧", "企鹅", "动物食物", "qq 企鹅 可爱"),
        EmojiEntry("🐔", "小鸡", "动物食物", "ji 鸡 小鸡 只因 坤 chicken"),
        EmojiEntry("🦆", "鸭子", "动物食物", "ya 冲鸭 加油鸭"),
        EmojiEntry("🐟", "摸鱼", "动物食物", "yu 摸鱼 咸鱼 划水"),
        EmojiEntry("🐮", "牛", "动物食物", "niu 牛逼 厉害"),
        EmojiEntry("🐎", "马", "动物食物", "ma 马上 冲"),
        EmojiEntry("🐉", "龙", "动物食物", "long 龙 霸气"),
        EmojiEntry("🧋", "奶茶", "动物食物", "nai cha 喝茶 快乐水"),
        EmojiEntry("☕", "咖啡", "动物食物", "ka fei 提神 上班 早安"),
        EmojiEntry("🍵", "喝茶", "动物食物", "cha 吃瓜 淡定 喝茶"),
        EmojiEntry("🍺", "啤酒干杯", "动物食物", "jiu 喝酒 干杯 聚会"),
        EmojiEntry("🍻", "碰杯", "动物食物", "干杯 庆祝 喝酒"),
        EmojiEntry("🍔", "汉堡", "动物食物", "吃 午饭 快餐"),
        EmojiEntry("🍜", "拉面", "动物食物", "吃面 晚饭 夜宵"),
        EmojiEntry("🍰", "蛋糕", "动物食物", "生日 甜品 开心"),
        EmojiEntry("🍉", "吃瓜", "动物食物", "gua 吃瓜 围观 西瓜"),
        EmojiEntry("🍓", "草莓", "动物食物", "水果 甜 可爱"),
        EmojiEntry("🍗", "鸡腿", "动物食物", "加鸡腿 奖励 好吃"),
        EmojiEntry("🌶️", "辣椒", "动物食物", "辣 够味"),

        // 日常
        EmojiEntry("✅", "完成勾选", "日常", "ok 完成 对 收到 已搞定"),
        EmojiEntry("❌", "叉号取消", "日常", "no 错 不行 取消"),
        EmojiEntry("❓", "问号", "日常", "什么 疑问 啥"),
        EmojiEntry("❗", "感叹号", "日常", "注意 重要 震惊"),
        EmojiEntry("💡", "灵感灯泡", "日常", "idea 主意 想到 提示"),
        EmojiEntry("📌", "图钉置顶", "日常", "重点 提醒 标记"),
        EmojiEntry("⏰", "闹钟提醒", "日常", "时间 快了 提醒"),
        EmojiEntry("🎵", "音符", "日常", "音乐 唱歌 开心"),
        EmojiEntry("🎮", "游戏手柄", "日常", "打游戏 开黑 玩"),
        EmojiEntry("💻", "电脑搬砖", "日常", "工作 写代码 上班 摸鱼"),
        EmojiEntry("📱", "手机", "日常", "联系 发消息 刷手机"),
        EmojiEntry("💰", "钱袋暴富", "日常", "qian 发财 暴富 红包"),
        EmojiEntry("🧧", "红包", "日常", "hong bao 发财 恭喜 过年"),
        EmojiEntry("🚀", "火箭起飞", "日常", "qi fei 冲 加速 厉害"),
        EmojiEntry("🏠", "回家", "日常", "下班 家里 休息"),
        EmojiEntry("🌙", "晚安月亮", "日常", "wan an 晚上 睡觉"),
        EmojiEntry("☀️", "早安太阳", "日常", "zao an 晴天 开心"),
        EmojiEntry("🌈", "彩虹", "日常", "好运 美好 开心"),
        EmojiEntry("☔", "下雨", "日常", "雨天 带伞"),
        EmojiEntry("❄️", "雪花", "日常", "下雪 冬天 冷")
    )

    private val byGlyph = all.associateBy { it.glyph }

    fun filter(category: String, keyword: String, recentGlyphs: List<String>): List<EmojiEntry> {
        val base = when (category) {
            "最近" -> recentGlyphs.mapNotNull { g ->
                byGlyph[g] ?: g.takeIf { it.isNotBlank() }?.let { EmojiEntry(it, "常用", "最近", "") }
            }
            "全部", "" -> all
            else -> all.filter { it.category == category }
        }

        val kw = keyword.trim()
        if (kw.isEmpty()) return base
        return base.filter { e ->
            e.glyph.contains(kw, ignoreCase = true) ||
                e.name.contains(kw, ignoreCase = true) ||
                e.keywords.contains(kw, ignoreCase = true) ||
                e.category.contains(kw, ignoreCase = true)
        }
    }
}
