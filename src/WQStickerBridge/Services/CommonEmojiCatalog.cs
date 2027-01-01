using System;
using System.Collections.Generic;
using System.Linq;

namespace WQStickerBridge.Services;

public sealed record EmojiEntry(string Glyph, string Name, string Category, string Keywords);

public static class CommonEmojiCatalog
{
    public static readonly string[] Categories =
    {
        "全部",
        "最近",
        "表情",
        "手势",
        "氛围",
        "动物食物",
        "日常"
    };

    public static readonly IReadOnlyList<EmojiEntry> All = new List<EmojiEntry>
    {
        // 表情 (Faces & Emotions)
        new("😂", "笑哭", "表情", "xiao ku haha 搞笑 哈哈 lol"),
        new("🤣", "笑得满地打滚", "表情", "xiao haha 爆笑 哈哈 rofl"),
        new("😅", "流汗笑", "表情", "han 尴尬 苦笑 汗颜"),
        new("😊", "微笑", "表情", "wei xiao 开心 礼貌 笑"),
        new("😁", "露齿笑", "表情", "xiao 嘻嘻 开心"),
        new("😆", "眯眼大笑", "表情", "xiao 哈哈 开心"),
        new("😉", "眨眼", "表情", "wink 俏皮 暗示"),
        new("😋", "馋嘴", "表情", "好吃 美味 吐舌 馋"),
        new("😎", "墨镜酷", "表情", "ku 帅 酷 cool 厉害"),
        new("😍", "花痴", "表情", "ai 喜欢 爱慕 星星眼"),
        new("🥰", "满心欢喜", "表情", "ai 爱心 甜蜜 喜欢"),
        new("😘", "飞吻", "表情", "qin 亲亲 么么哒 kiss"),
        new("🥳", "庆祝", "表情", "party 派对 生日 恭喜"),
        new("🤩", "星星眼", "表情", "崇拜 哇 厉害 惊艳"),
        new("🥹", "含泪感动", "表情", "gan dong 委屈 感动 谢谢"),
        new("🥺", "恳求大眼", "表情", "可怜 求求 拜托 委屈"),
        new("😭", "大哭", "表情", "ku 泪奔 破防 呜呜 cry"),
        new("😢", "流泪", "表情", "ku 难过 伤心 哭"),
        new("😤", "傲娇喷气", "表情", "生气 哼 得意 气呼呼"),
        new("😡", "愤怒", "表情", "sheng qi 骂人 怒 火大 angry"),
        new("🤬", "爆粗口", "表情", "骂人 生气 怒"),
        new("😱", "吓呆", "表情", "xia 震惊 尖叫 恐怖 omg"),
        new("😳", "脸红惊讶", "表情", "害羞 社死 惊讶"),
        new("🤯", "大脑爆炸", "表情", "震惊 炸裂 离谱 mindblown"),
        new("🥵", "热化了", "表情", "re 好热 发烧 脸红"),
        new("🥶", "冻僵了", "表情", "leng 好冷 冰冻 凉凉"),
        new("🤔", "思考", "表情", "si kao 疑问 琢磨 hmm"),
        new("🤨", "挑眉怀疑", "表情", "怀疑 地铁老人 就这"),
        new("🙄", "翻白眼", "表情", "无语 嫌弃 白眼"),
        new("😑", "面无表情", "表情", "无语 麻了 沉默"),
        new("😐", "冷漠", "表情", "无语 淡定 嗯"),
        new("😶", "沉默无言", "表情", "闭嘴 无语 沉默"),
        new("😏", "坏笑", "表情", "得意 懂的都懂 滑稽"),
        new("😒", "不爽", "表情", "嫌弃 切 不屑"),
        new("🙃", "倒微笑", "表情", "呵呵 微笑 阴阳怪气 崩溃"),
        new("🫠", "融化", "表情", "社死 尴尬 算了 摆烂"),
        new("🫡", "敬礼", "表情", "收到 好的 明白 致敬 salute"),
        new("🤭", "偷笑", "表情", "捂嘴 嘻嘻 吃瓜"),
        new("🤫", "嘘保密", "表情", "小声 别说 保密"),
        new("🫣", "偷看", "表情", "害羞 暗中观察 窥屏"),
        new("😴", "睡觉", "表情", "shui 困 晚安 zzz"),
        new("🥱", "打哈欠", "表情", "困 无聊 累了"),
        new("🤤", "流口水", "表情", "馋 好吃 想要"),
        new("🤮", "呕吐", "表情", "tu 恶心 吐了"),
        new("🤢", "恶心", "表情", "不舒服 晕"),
        new("🤒", "生病发烧", "表情", "生病 感冒 难受"),
        new("😵‍💫", "头晕目眩", "表情", "yun 晕了 懵了"),
        new("🤡", "小丑", "表情", "xiao chou 小丑竟是我自己 clown"),
        new("👻", "幽灵", "表情", "gui 鬼 可爱 调皮"),
        new("💀", "骷髅", "表情", "死了 笑死 离谱 完蛋 dead"),
        new("💩", "便便", "表情", "shi 屎 搞笑"),

        // 手势 (Gestures & People)
        new("👍", "点赞", "手势", "zan 棒 好的 厉害 牛 ok"),
        new("👎", "踩", "手势", "差评 不行 弱"),
        new("👌", "OK", "手势", "ok 好的 没问题 可以"),
        new("👏", "鼓掌", "手势", "掌声 厉害 恭喜 啪啪"),
        new("🙌", "举手欢呼", "手势", "万岁 开心 耶"),
        new("🙏", "双手合十", "手势", "拜托 谢谢 祈祷 感恩 辛苦"),
        new("🤝", "握手", "手势", "合作 成交 同意 感谢"),
        new("✌️", "耶胜利", "手势", "ye 剪刀手 胜利 开心"),
        new("🤞", "祝好运", "手势", "祈祷 好运 拜托"),
        new("🫶", "比心", "手势", "bi xin 爱心 谢谢 喜欢"),
        new("🫰", "手指比心", "手势", "bi xin 钱 喜欢"),
        new("💪", "加油肌肉", "手势", "jia you 强 努力 冲"),
        new("👊", "碰拳", "手势", "加油 兄弟 打拳"),
        new("🤙", "666打电话", "手势", "666 牛 联系"),
        new("👋", "挥手再见", "手势", "hi hello 拜拜 你好 再见"),
        new("🤚", "停一下", "手势", "等等 停 举手"),
        new("✍️", "记笔记", "手势", "写字 记录 学习"),
        new("👀", "暗中观察", "手势", "kan 吃瓜 看看 眼睛 围观"),
        new("🙋", "举手提问", "手势", "我来 举手 报到"),
        new("🤦", "捂脸", "手势", "wu lian 无奈 崩溃 丢人"),
        new("🤷", "摊手无奈", "手势", "不知道 没办法 随便"),
        new("🙇", "鞠躬道歉", "手势", "对不起 感谢 拜托 抱歉"),

        // 氛围 (Hearts, Effects & Celebrations)
        new("❤️", "红心", "氛围", "xin 爱 喜欢 爱心 love"),
        new("🧡", "橙心", "氛围", "xin 温暖 爱心"),
        new("💛", "黄心", "氛围", "xin 友谊 爱心"),
        new("💚", "绿心", "氛围", "xin 微信 爱心"),
        new("💙", "蓝心", "氛围", "xin qq 爱心"),
        new("💜", "紫心", "氛围", "xin 爱心"),
        new("🖤", "黑心", "氛围", "xin 酷 暗黑"),
        new("🤍", "白心", "氛围", "xin 纯洁 爱心"),
        new("💔", "心碎", "氛围", "难过 扎心 伤心"),
        new("❤️‍🔥", "燃烧的心", "氛围", "热血 激情 超级爱"),
        new("💯", "满分", "氛围", "100 完美 同意 必须"),
        new("✨", "闪耀星星", "氛围", "liang 精致 好看 闪亮"),
        new("🔥", "火爆", "氛围", "huo 燃 热门 厉害 fire"),
        new("💥", "爆炸", "氛围", "boom 炸裂 震撼"),
        new("⚡", "闪电", "氛围", "kuai 效率 速度 冲"),
        new("🎉", "拉花庆祝", "氛围", "gong xi 恭喜 撒花 派对"),
        new("🎊", "彩球庆祝", "氛围", "庆祝 开心 节日"),
        new("㊗️", "祝贺", "氛围", "zhu zhu he 祝 恭喜 祝福 庆祝 节日 新年 喜庆"),
        new("🏆", "奖杯", "氛围", "第一 冠军 厉害 牛"),
        new("🎁", "礼物", "氛围", "生日 福利 惊喜"),
        new("🌹", "玫瑰花", "氛围", "hua 浪漫 谢谢 鲜花"),
        new("💐", "花束", "氛围", "hua 祝福 感谢"),
        new("💢", "怒气符号", "氛围", "生气 烦躁"),
        new("💤", "睡觉符号", "氛围", "困 晚安 睡了"),
        new("💬", "对话气泡", "氛围", "聊天 消息"),

        // 动物食物 (Animals & Food)
        new("🐶", "狗头", "动物食物", "gou doge 狗 滑稽 旺"),
        new("🐱", "猫咪", "动物食物", "mao 猫咪 可爱 喵"),
        new("🐼", "熊猫", "动物食物", "xiong mao 国宝 可爱"),
        new("🐷", "猪头", "动物食物", "zhu 猪 可爱 笨"),
        new("🐸", "青蛙", "动物食物", "wa 蛙 佩佩 搞笑"),
        new("🐵", "猴子", "动物食物", "hou 猴 调皮"),
        new("🐧", "企鹅", "动物食物", "qq 企鹅 可爱"),
        new("🐔", "小鸡", "动物食物", "ji 鸡 小鸡 只因 坤 chicken"),
        new("🦆", "鸭子", "动物食物", "ya 冲鸭 加油鸭"),
        new("🐟", "摸鱼", "动物食物", "yu 摸鱼 咸鱼 划水"),
        new("🐮", "牛", "动物食物", "niu 牛逼 厉害"),
        new("🐎", "马", "动物食物", "ma 马上 冲"),
        new("🐉", "龙", "动物食物", "long 龙 霸气"),
        new("🧋", "奶茶", "动物食物", "nai cha 喝茶 快乐水"),
        new("☕", "咖啡", "动物食物", "ka fei 提神 上班 早安"),
        new("🍵", "喝茶", "动物食物", "cha 吃瓜 淡定 喝茶"),
        new("🍺", "啤酒干杯", "动物食物", "jiu 喝酒 干杯 聚会"),
        new("🍻", "碰杯", "动物食物", "干杯 庆祝 喝酒"),
        new("🍔", "汉堡", "动物食物", "吃 午饭 快餐"),
        new("🍜", "拉面", "动物食物", "吃面 晚饭 夜宵"),
        new("🍰", "蛋糕", "动物食物", "生日 甜品 开心"),
        new("🍉", "吃瓜", "动物食物", "gua 吃瓜 围观 西瓜"),
        new("🍓", "草莓", "动物食物", "水果 甜 可爱"),
        new("🍗", "鸡腿", "动物食物", "加鸡腿 奖励 好吃"),
        new("🌶️", "辣椒", "动物食物", "辣 够味"),

        // 日常 (Daily, Symbols & Tech)
        new("✅", "完成勾选", "日常", "ok 完成 对 收到 已搞定"),
        new("❌", "叉号取消", "日常", "no 错 不行 取消"),
        new("❓", "问号", "日常", "什么 疑问 啥"),
        new("❗", "感叹号", "日常", "注意 重要 震惊"),
        new("💡", "灵感灯泡", "日常", "idea 主意 想到 提示"),
        new("📌", "图钉置顶", "日常", "重点 提醒 标记"),
        new("⏰", "闹钟提醒", "日常", "时间 快了 提醒"),
        new("🎵", "音符", "日常", "音乐 唱歌 开心"),
        new("🎮", "游戏手柄", "日常", "打游戏 开黑 玩"),
        new("💻", "电脑搬砖", "日常", "工作 写代码 上班 摸鱼"),
        new("📱", "手机", "日常", "联系 发消息 刷手机"),
        new("💰", "钱袋暴富", "日常", "qian 发财 暴富 红包"),
        new("🧧", "红包", "日常", "hong bao 发财 恭喜 过年"),
        new("🚀", "火箭起飞", "日常", "qi fei 冲 加速 厉害"),
        new("🏠", "回家", "日常", "下班 家里 休息"),
        new("🌙", "晚安月亮", "日常", "wan an 晚上 睡觉"),
        new("☀️", "早安太阳", "日常", "zao an 晴天 开心"),
        new("🌈", "彩虹", "日常", "好运 美好 开心"),
        new("☔", "下雨", "日常", "雨天 带伞"),
        new("❄️", "雪花", "日常", "下雪 冬天 冷")
    };

    public static IEnumerable<EmojiEntry> Filter(string category, string keyword, IReadOnlyList<string> recentGlyphs)
    {
        IEnumerable<EmojiEntry> source;

        if (category == "最近")
        {
            var lookup = All.ToDictionary(e => e.Glyph, StringComparer.Ordinal);
            var list = new List<EmojiEntry>();
            foreach (var g in recentGlyphs)
            {
                if (lookup.TryGetValue(g, out var entry))
                    list.Add(entry);
                else if (!string.IsNullOrWhiteSpace(g))
                    list.Add(new EmojiEntry(g, "常用", "最近", string.Empty));
            }
            source = list;
        }
        else if (category == "全部" || string.IsNullOrEmpty(category))
        {
            source = All;
        }
        else
        {
            source = All.Where(e => e.Category == category);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            string kw = keyword.Trim();
            source = source.Where(e =>
                e.Glyph.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                e.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                e.Keywords.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                e.Category.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        return source;
    }
}
