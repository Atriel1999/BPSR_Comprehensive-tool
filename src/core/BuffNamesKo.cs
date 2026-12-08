using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Stellar.EliteTarget;

/// <summary>
/// Korean names for buffs that have only a Chinese developer name (NameDesign) in the game table: the G-grade factor buffs
/// (3050010–3060590, 173 rows in the 12-08 run.lua dump bt_psyicon_out.txt), e.g. 冰魔稳态G2-子BUFF → 프메안정 G2 (보조 버프).
/// Class short names are the user's (12-08); factor words follow the S4 glossary (bpsr_s4_glossary).
/// </summary>
internal static class BuffNamesKo
{
	private static readonly Dictionary<string, string> Prefix = new Dictionary<string, string>
	{
		["雷影"] = "스블",
		["青岚"] = "윈나",
		["冰魔"] = "프메",
		["神射"] = "아처",
		["神盾"] = "실나",
		["巨刃"] = "헤가",
		["森语"] = "실반",
		["灵魂"] = "기타",
		["赤焰"] = "트윈",
		["极性"] = "극성"
	};

	private static readonly Dictionary<string, string> Suffix = new Dictionary<string, string>
	{
		["子BUFF"] = "보조 버프",
		["计时器"] = "타이머",
		["叠层"] = "중첩",
		["盾"] = "보호막",
		["护盾"] = "보호막",
		["减伤"] = "피해 감소"
	};

	// (class or kind)(稳态)G(n)(-suffix)
	private static readonly Regex Grade = new Regex("^(雷影|青岚|冰魔|神射|神盾|巨刃|森语|灵魂|赤焰|通用|极性)?(稳态)?G(\\d+)\\s*-?\\s*(.*)$", RegexOptions.CultureInvariant);

	// Buffs seen in play with only a developer name (buff_cn_seen.txt, 5 dungeon runs 12-08), the ones that mean something in a fight.
	// Skill and class words follow the S4 glossary (玄冰 미스틱 아이스, 冻结寒风 프로즌 게일, 神圣印记 신성 인장, 光明决心 결의의 빛,
	// 绯炎追命 적염 추격, 地火流星 지옥불 유성, 断章 악장 끊기, 激涌五重奏 격렬한 오중주, 寒风凝聚 냉기 응집, 霜爆 서리 폭발,
	// 卡特格里夫 카트그리프, 罗罗拉 로로라, 毛球 모구, 角羊 뿔염소); the rest is a plain translation.
	private static readonly Dictionary<string, string> Exact = new Dictionary<string, string>
	{
		["持续回复冰晶BUFF"] = "얼음 수정 지속 회복",
		["极寒BUFF"] = "극한",
		["开启-玄冰资源"] = "미스틱 아이스 자원",
		["冻结寒风-蓄力层数"] = "프로즌 게일 충전 중첩",
		["法杖冰属性层数表现"] = "지팡이 얼음 중첩",
		["消耗玄冰的冰矛增伤"] = "미스틱 아이스 소모 얼음 창 대미지 증가",
		["冰箱减速BUFF"] = "얼음 상자 감속",
		["冻结前判断BUFF"] = "빙결 직전",
		["霜爆 aoe子buff"] = "서리 폭발 광역 (보조 버프)",
		["寒风凝聚子BUFF"] = "냉기 응집 (보조 버프)",
		["召唤水球BUFF"] = "물방울 소환",
		["神圣印记"] = "신성 인장",
		["命中印记"] = "명중 인장",
		["神圣印记伤害"] = "신성 인장 대미지",
		["光明决心标记"] = "결의의 빛 표식",
		["神圣领域的庇护"] = "신성 영역의 가호",
		["通用5s单体嘲讽"] = "5초 단일 도발",
		["绯炎追命子BUFF"] = "적염 추격 (보조 버프)",
		["引燃buff效果"] = "점화",
		["地火流星召唤兽"] = "지옥불 유성 소환수",
		["断章_BK效率"] = "악장 끊기 BK 효율",
		["断章_BK增伤"] = "악장 끊기 BK 대미지 증가",
		["双重旋律治疗"] = "이중 선율 치료",
		["音域扩充添加主属性"] = "음역 확장 주 능력치",
		["烈焰幻想回血"] = "불꽃 환상 회복",
		["特攻B回血"] = "특수 공격 B 회복",
		["激涌五重奏治疗"] = "격렬한 오중주 치료",
		["激流恢复buff"] = "격류 회복",
		["吉他大招衰减护盾"] = "기타 궁극기 보호막 (감소)",
		["狂野奏曲治疗"] = "야생 주곡 치료",
		["宁静奏曲治疗"] = "고요한 주곡 치료",
		["大招基础治疗"] = "궁극기 기본 치료",
		["大招最大治疗"] = "궁극기 최대 치료",
		["激涌五重奏加生命波动效果"] = "격렬한 오중주 생명 파동",
		["无敌"] = "무적",
		["被救起来无敌"] = "부활 후 무적",
		["喝药通用动作"] = "물약 사용",
		["英雄本通用团灭恢复血量清理CD"] = "전멸 후 체력 회복·쿨 초기화",
		["风龙暴击伤害"] = "이그레우스 치명타 대미지",
		["光翼展开"] = "빛의 날개 전개",
		["塔塔一刀流"] = "타타 1도류",
		["塔塔二刀流"] = "타타 2도류",
		["塔塔三刀流"] = "타타 3도류",
		["罗罗拉-主动记时"] = "로로라 타이머",
		["远天的神槛复用治疗小机器人回血"] = "치료 로봇 회복",
		["远天的神槛卡特格里夫极昼导弹生成BUFF"] = "카트그리프 백야 미사일",
		["毛球王-AOE"] = "모구 왕 광역",
		["双子角羊-暗羊-AOE"] = "쌍둥이 뿔염소 어둠 광역",
		["S4誓言升级"] = "S4 서약 강화",
		["S4试炼增益表现（一档）"] = "S4 시련 강화 1단계",
		["S4词缀-可以交互装置"] = "S4 장치 상호작용 가능",
		// second batch (buff_cn_seen.txt, 12-09 runs incl. 윌다·나뽀 dungeons); 薇尔达 윌다, 法法菈 파파라, 娜宝 나뽀, 哥布林 고블린,
		// 虚蚀 허식, 勇气风环 윈드 오라, 生命屏障 체력 장벽, 魔法增效强度 마법 증폭 강도, 狼之契约 늑대의 계약 from the glossary
		["标记-在领域内"] = "영역 안 표식",
		["15%元素减免"] = "원소 피해 15% 감소",
		["残废"] = "불구",
		["大招B治疗"] = "궁극기 B 치료",
		["普攻第一第二段回血"] = "일반 공격 1·2타 회복",
		["普攻第三段回血"] = "일반 공격 3타 회복",
		["普攻第四段回血"] = "일반 공격 4타 회복",
		["锁定点名通用（持续15s可配时间"] = "대상 지정 표식 (15초)",
		["精英鲨鱼唤雷"] = "정예 상어 낙뢰 소환",
		["治疗机器人辅助治疗BUFF"] = "치료 로봇 보조 치료",
		["哥布林方向盾"] = "고블린 방향 방패",
		["娜宝吉他分散波"] = "나뽀 기타 분산파",
		["幻祸娜宝-娜宝炸弹"] = "환상 재해 나뽀 폭탄",
		["勇气风环攻击判定BUFF"] = "윈드 오라 공격",
		["薇尔达道中P5开场跪地"] = "윌다 P5 시작 무릎 꿇기",
		["薇尔达道中召唤法法菈幻影用BUFF"] = "윌다 파파라 환영 소환",
		["薇尔达道中召唤薇尔达幻影用BUFF"] = "윌다 환영 소환",
		["薇尔达道中法法菈幻影攻击受击特效召唤"] = "파파라 환영 공격",
		["BOSS-压团血伤害光环（伤害）"] = "보스 파티 체력 압박 오라 (피해)",
		["玩家-领域掉血（伤害）"] = "영역 체력 감소 (피해)",
		["分散点名buff"] = "산개 표식",
		["道中dot"] = "지속 피해",
		["清cd和回满生命"] = "쿨 초기화·체력 회복",
		["斥力甩尾"] = "척력 꼬리 휘두르기",
		["boss吸收核心-回血狂暴"] = "보스 코어 흡수 회복·광폭화",
		["全体落雷"] = "전체 낙뢰",
		["魔攻+精英增伤"] = "마법 공격력·정예 대상 대미지 증가",
		["魔法增效强度"] = "마법 증폭 강도",
		["生命屏障护盾"] = "체력 장벽 보호막",
		["雷电之种"] = "번개의 씨앗",
		["狼之契约-狼飞扑标记"] = "늑대의 계약 덮치기 표식",
		["清空虚蚀"] = "허식 제거",
		["S4副本开关打开后 给玩家上的buff"] = "S4 던전 장치 작동",
		// effect / internal ones, named too (user 12-09: name everything that needs it)
		["BreakLoop动作通用Shader变色"] = "브레이크 색 변화",
		["BreakLoop动作通用Shader变色（精英用）"] = "브레이크 색 변화 (정예)",
		["被救表现BUFF"] = "부활 연출",
		["武器使切换武器溶解BUFF"] = "무기 전환 연출",
		["可叠层空BUFF(ID引用过多)"] = "빈 중첩 버프",
		["跑酷-幻影冲刺qte第一档快速回复速率"] = "환영 질주 QTE 1단계 빠른 회복",
		["跑酷-幻影冲刺qte第二档低速回复速率"] = "환영 질주 QTE 2단계 느린 회복",
		["武器使团结之力检测"] = "단결의 힘 검사",
		["检测职业"] = "직업 검사",
		["S4宝藏怪创建虚拟体"] = "S4 보물 몬스터 생성",
		["转场屏幕效果（极速版）"] = "장면 전환 화면 효과 (빠름)",
		["黯影通用点名特效"] = "검은 안개 지정 표식 효과",
		["剑士披萨召唤器"] = "검사 피자 소환기",
		["玩家用模糊"] = "화면 흐림",
		["普攻连段"] = "일반 공격 연타",
		["第一次切换次元"] = "첫 차원 전환",
		["黑球命中"] = "검은 구체 명중",
		["黑白闪（接刀）"] = "흑백 섬광 (연결 공격)",
		["幻祸娜宝通用转场"] = "환상 재해 나뽀 장면 전환",
		["玩家-屏幕闪白效果"] = "화면 흰 섬광",
		["aoe表现buff"] = "광역 연출",
		["星轨表现buff"] = "별 궤적 연출",
		["召唤表现buff"] = "소환 연출",
		["技能阶数"] = "스킬 단계",
		["共鸣飘灵魂特效"] = "공명 영혼 효과",
		["刀数判定"] = "타수 판정",
		["————叠层"] = "중첩",
		["————属性buff"] = "능력치 버프",
		["————效果buff"] = "효과 버프",
		// raid batch (12-09, 9 raids): class and imagine buffs only, monster mechanics left out (user). Glossary: 治疗链接 치료 연쇄,
		// 石域 바위의 영역, 鼓舞 고무, 自然护盾 자연 실드, 复苏 소생, 共生之息 공생의 기운, 幻影狼袭 환영 늑대 습격, 魔狼撕咬 늑대 마수의 물어뜯기,
		// 灵箭 신비한 화살, 爆破箭矢 폭파의 화살, 冰霜冲击 프로스트 쇼크, 剧毒蜂巢 맹독 민의 둥지, 炎角 화염뿔, 飓风哥布林王 태풍 고블린 왕,
		// 山贼首领 산적 대장, 鱼人战士 리자드맨 전사, 荆棘 가시, 龙卷 토네이도
		["治疗链子BUFF"] = "치료 연쇄 (보조 버프)",
		["特殊攻击治疗"] = "특수 공격 치료",
		["石域--友方防御力"] = "바위의 영역 아군 방어력",
		["石域--降低攻速"] = "바위의 영역 공격 속도 감소",
		["鼓舞专家_加属性"] = "고무 전문가 능력치 증가",
		["溢出治疗"] = "초과 치료",
		["溢出CD"] = "초과 치료 쿨",
		["自然护盾_子BUFF_目标身上cd"] = "자연 실드 대상 쿨",
		["复苏光环监控BUFF"] = "소생 오라 감시",
		["复苏光环cd"] = "소생 오라 쿨",
		["共生之息-最大生命值提升"] = "공생의 기운 최대 HP 증가",
		["蓝花花护盾"] = "파란 꽃 보호막",
		["定时落种种"] = "시한 씨앗",
		["荆棘"] = "가시",
		["镰刀精进标记buff"] = "낫 숙련 표식",
		["幻影狼袭-子BUFF"] = "환영 늑대 습격 (보조 버프)",
		["魔狼撕咬_生命流失"] = "늑대 마수의 물어뜯기 생명력 유실",
		["魔狼撕咬-子BUFF2"] = "늑대 마수의 물어뜯기 (보조 버프 2)",
		["灵箭追踪-子BUFF"] = "신비한 화살 추적 (보조 버프)",
		["生命流失-子BUFF2"] = "생명력 유실 (보조 버프 2)",
		["爆破箭矢-子BUFF"] = "폭파의 화살 (보조 버프)",
		["冰霜冲击-子BUFF"] = "프로스트 쇼크 (보조 버프)",
		["炼狱火车效果"] = "연옥 열차 효과",
		["炼狱火车触发计次"] = "연옥 열차 발동 횟수",
		["剧毒蜂巢-易伤自身生效"] = "맹독 민의 둥지 받는 피해 증가",
		["剧毒蜂巢-爆炸AOE"] = "맹독 민의 둥지 폭발 광역",
		["剧毒蜂巢-dot易伤"] = "맹독 민의 둥지 지속 피해·받는 피해 증가",
		["炎角-主动触发"] = "화염뿔 발동",
		["召唤大龙卷"] = "큰 토네이도 소환",
		["风哥布林王-主动-触发"] = "태풍 고블린 왕 액티브 발동",
		["风哥布林王-被动-触发"] = "태풍 고블린 왕 패시브 발동",
		["山贼首领-被动-子buff dot"] = "산적 대장 패시브 지속 피해",
		["鱼人战士-被动-触发"] = "리자드맨 전사 패시브 발동",
		// 12-09 morning: 风龙 is the boss Igoreus (이그레우스, user); 3054412 belongs to 圣环 디바인 서클 (parent buff 3054410)
		["奶最大生命百分比"] = "디바인 서클 최대 HP 비례 치료",
		["风龙回血buff"] = "이그레우스 HP 회복"
	};

	/// <summary>Name for a developer name, or null when there is none. tr turns the Korean words into the UI language
	/// (Lang.en/ja.json keys are the Korean names, 12-09); null keeps Korean.</summary>
	public static string? Of(string design, System.Func<string, string>? tr = null)
	{
		if (string.IsNullOrEmpty(design))
		{
			return null;
		}
		System.Func<string, string> T = tr ?? ((string x) => x);
		if (Exact.TryGetValue(design.Trim(), out string? exact))
		{
			return T(exact);
		}
		Match m = Grade.Match(design.Trim());
		if (!m.Success || (m.Groups[1].Length == 0 && m.Groups[2].Length == 0))
		{
			return null;
		}
		// short names the user asked for (12-08): class + 안정 written together ("프메안정 G2"); 稳态 alone and 通用稳态 are plain "안정"
		// 通用 (common) is left out: the user wants plain "안정" for it (12-08). Other languages put a space between the words.
		bool ko = T("안정") == "안정";
		string head = (m.Groups[1].Length > 0 && Prefix.TryGetValue(m.Groups[1].Value, out string? pre)) ? Cls(pre, T) : "";
		if (m.Groups[2].Length > 0)
		{
			head += ((ko || head.Length == 0) ? "" : " ") + T("안정");
		}
		string name = (head + " G" + m.Groups[3].Value).Trim();
		string tail = m.Groups[4].Value.Trim();
		if (tail.Length > 0)
		{
			string key = tail.ToUpperInvariant();
			name += " (" + (Suffix.TryGetValue(key, out string? sfx) ? T(sfx) : tail) + ")";
		}
		return name;
	}

	// "기타" is also the plain word "other" in the language files, so the class goes through its own key
	private static string Cls(string pre, System.Func<string, string> T)
	{
		if (pre != "기타")
		{
			return T(pre);
		}
		string t = T("기타(직업)");
		return (t == "기타(직업)") ? pre : t;
	}
}
