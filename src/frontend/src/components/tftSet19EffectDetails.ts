import type { AppLanguage } from '../types/models';

export type LocalizedTraitText = Record<AppLanguage, string>;
type Cell = string | LocalizedTraitText;
type Row = readonly [at: number, ...cells: Cell[]];
type Note = readonly [label: LocalizedTraitText, detail: LocalizedTraitText];
type Sheet = {
  intro?: LocalizedTraitText;
  basis?: 'stars' | 'unique' | 'related';
  columns?: readonly LocalizedTraitText[];
  rows?: readonly Row[];
  notes?: readonly Note[];
  dec8?: true;
};

const w = (tw: string, cn: string, en: string): LocalizedTraitText => ({ 'zh-TW': tw, 'zh-CN': cn, en });
const effect = w('效果', '效果', 'Effect');
const bonus = w('額外效果', '额外效果', 'Extra effect');
const condition = w('觸發條件', '触发条件', 'Trigger');
const flatHealth = w('生命', '生命值', 'Health');
const attackSpeed = w('攻速', '攻速', 'Attack speed');
const damageAmp = w('傷害增幅', '伤害增幅', 'Damage Amp');
const durability = w('續戰力', '伤害减免', 'Durability');
const team = w('全隊', '全队', 'Team');
const offense = w('物攻／魔攻', '攻击力／法强', 'AD / AP');
const prismatic = w('稜鏡任務', '棱彩任务', 'Prismatic quest');
const stars = w('依英雄星等', '按英雄星级', 'By champion star level');
const rows = (columns: readonly LocalizedTraitText[], values: readonly Row[], other: Sheet = {}): Sheet =>
  ({ ...other, columns, rows: values });
const tiers = (values: readonly Row[], other: Sheet = {}): Sheet => rows([effect], values, other);
const unique = (...notes: Note[]): Sheet => ({ basis: 'unique', notes });
const quest = w('需完成專屬任務，單靠場上人數或星等不會啟動。',
  '需完成专属任务，仅靠场上人数或星级不会激活。',
  'Requires the dedicated quest; board count or star level alone does not activate it.');

// Patch reference, never a reconstruction of the clip's stats.
// Identity and localized names: Riot Data Dragon 16.24.1 tft-trait.json.
// Mechanics: Riot's Prismatic Tour overview / Chapter I; numerical facts are
// from the 19.1 Riot client export (19.1.0.6056524, with mirrored hotfix data).
// A → B values are original → Dec 8, confirmed in Riot's 19.1 patch notes;
// the mirror can already have B even when it shows the original build number.
export const set19EffectDetails: Readonly<Record<string, Sheet>> = {
  DA_Akali_TrueDamage19_UniqueTrait: unique(
    [w('A 面', 'A 面', 'A-side'), w('True Damage 阿卡莉的被動改為產出金幣。', '真实伤害阿卡丽的被动改为产出金币。', 'True Damage Akali’s passive generates gold.')],
    [w('B 面', 'B 面', 'B-side'), w('同一被動改為回復玩家的生命。', '同一被动改为回复玩家生命值。', 'Her passive restores Tactician Health instead.')],
  ),
  DA_Alistar19_UniqueTrait: unique(
    [condition, w('開戰時，最強的亞歷斯塔須有超過 450 額外生命。', '开战时，最强的阿利斯塔须有超过 450 额外生命值。',
      'Your strongest Alistar needs more than 450 bonus Health at combat start.')],
    [effect, w('符合條件即獲得 15% 續戰力。', '符合条件即获得 15% 伤害减免。', 'Meeting the requirement grants 15% Durability.')],
  ),
  DA_Amumu19_UniqueTrait: unique(
    [condition, w('開戰時，阿姆姆的相鄰格不能有友軍。', '开战时，阿木木的相邻格不能有友军。', 'Amumu starts combat with no adjacent ally.')],
    [stars, w('1／2／3 星：各增加 25／40／55 物防與魔防。', '1／2／3 星：各增加 25／40／55 护甲与魔抗。',
      'At 1/2/3 stars, gain 25/40/55 Armor and the same Magic Resist.')],
  ),
  DA_Arcanist19: rows([w('隊伍魔攻', '队伍法强', 'Team AP'), w('奧術大師魔攻', '法师法强', 'Arcanist AP')],
    [[2, '12%', '25%'], [4, '18%', '50%'], [6, '30%', '75%']]),
  DA_Bodyguard19: rows([w('保鑣加成（雙防）', '护卫加成（双抗）', 'Bodyguard bonus (both)')],
    [[2, '22'], [4, '55'], [6, '105']], {
      intro: w('至少一名保鑣存活時，其他友軍獲得 15 物防及 15 魔防。',
        '至少一名护卫生存时，其他友军获得 15 护甲和 15 魔抗。',
        'With at least one Bodyguard alive, other allies get 15 Armor and 15 Magic Resist.'),
    }),
  DA_BaronNashor19_UniqueTrait: unique(
    [effect, w('巴龍納什不受控場並佔用 2 個人口。', '纳什男爵免受控制并占用 2 个人口。', 'Baron is unstoppable and uses two team slots.')],
    [stars, w('首度施法後，從全體敵軍偷取 5%／5%／30% 物攻、魔攻、攻速與暴擊率。', '首次施法后，从全体敌军偷取 5%／5%／30% 攻击力、法强、攻速和暴击率。',
      'First cast steals 5%/5%/30% of all enemies’ AD, AP, Attack Speed and crit chance at 1/2/3 stars.')],
  ),
  DA_Choreographer19: rows([w('前兩排護盾', '前两排护盾', 'Front rows shield'), w('後排傷害增幅', '后排伤害增幅', 'Back rows Damage Amp')],
    [[2, '150', '6%'], [3, '225', '9%'], [4, '375', '13%'], [5, '550', '18%']], {
      intro: w('依開戰站位套用下列加成；編舞者自身享有雙倍。',
        '按开战站位获得下列加成；编舞者自身获得双倍。',
        'Starting hexes determine the bonus. Choreographers double the listed value.'),
    }),
  DA_Collab19: rows([offense], [[3, '12%'], [5, '22%']], {
    intro: w('每局合作成員不同。造成或受到傷害滿 8 次便獲得靈感及下列加成；單場玩家對戰每達 7 次靈感，就可得到合作棋子的複本。',
      '每局合作成员不同。造成或受到伤害满 8 次便获得灵感及下列加成；玩家对战中每达 7 次灵感，就可得到合作弈子的复制品。',
      'Collab rotates members each game. Eight hits dealt or taken inspire a member; every seven inspirations in player combat award Collab copies.'),
  }),
  DA_DemonVision19: tiers([
    [3, w('召喚煉獄偶像；搖滾樂成員星等越高，偶像越強。', '召唤炼狱偶像；摇滚乐成员星级越高，偶像越强。', 'Summon the Idol; it grows with Rock star levels.')],
    [4, w('偶像回復相當於搖滾樂成員所造成傷害的 10%。', '偶像回复相当于摇滚乐成员所造成伤害的 10%。', 'The Idol heals for 10% of damage Rock units deal.')],
    [5, w('偶像施法時，向能擊中最多敵人的方向發射衝擊波。', '偶像施法时，向能击中最多敌人的方向发射冲击波。', 'The Idol casts a blast toward the most enemies.')],
    [7, w('偶像每存活 3 秒釋出 2 道攻擊，以魔法傷害重現 18% 的搖滾樂成員傷害。', '偶像每存活 3 秒释放 2 道攻击，以魔法伤害重现 18% 的摇滚乐成员伤害。', 'Every 3 seconds the Idol fires 2 bolts, echoing 18% of the band’s damage as magic damage.')],
  ]),
  DA_DrMundo19_UniqueTrait: unique(
    [condition, w('立即獲得一份唱片合約，之後每 4 回合再獲得一份。', '立即获得一份唱片合约，之后每 4 回合再获得一份。',
      'Earn an initial Record Contract, then another every four rounds.')],
    [effect, w('簽約英雄 +5% 傷害增幅，每次擊殺讓蒙多永久 +25 生命。把簽約英雄下場或賣掉會拿回合約。',
      '签约英雄 +5% 伤害增幅，每次击杀让蒙多永久 +25 生命值。把签约英雄下场或卖掉会拿回合约。',
      'The signed unit gains 5% Damage Amp and each kill gives Mundo 25 permanent Health. Bench or sell the unit to recover the contract.')],
  ),
  DA_EDM19: tiers([[2, w('賈克斯和菲艾的技能各自強化。', '贾克斯和蔚的技能各自强化。', 'Upgrades both Jax and Vi’s abilities.')]], {
    notes: [
      [w('賈克斯', '贾克斯', 'Jax'), w('向最近 2 名敵軍射光束，造成 50／75／115% 魔攻的魔法傷害；每穿過一名敵軍，傷害減少 40%。',
        '向最近 2 名敌军射光束，造成 50／75／115% 法强的魔法伤害；每穿过一名敌军，伤害减少 40%。',
        'Beams target the two nearest enemies for 50/75/115% AP magic damage, losing 40% per enemy pierced.')],
      [w('菲艾', '蔚', 'Vi'), w('技能追加一記重擊，並按該技能傷害的 15% 回復生命。', '技能追加一记重击，并按该技能伤害的 15% 回复生命值。',
        'Adds a slam and heals for 15% of the ability’s damage.')],
    ],
  }),
  DA_Encore19: rows([w('追加投射物效果', '追加弹体效果', 'Extra projectile power')], [[2, '25%'], [4, '50%']]),
  DA_Frontman19: rows([w('首次施法前', '首次施法前', 'Before first cast'), w('首次施法後', '首次施法后', 'After first cast')],
    [[2, '15%', '25%'], [4, '22%', '40%'], [6, '35%', '60%']], {
      intro: w('全隊 +100 生命。主唱自己的生命加成會在首次施法後提高。',
        '全队 +100 生命值。主唱自身的生命加成会在首次施法后提高。',
        'The team gains 100 Health; Frontmen improve their own Health bonus on first cast.'),
    }),
  DA_Garen19_UniqueTrait: {
    ...unique(
      [condition, w('蓋倫的生命降至 35% 時觸發。', '盖伦的生命值降至 35% 时触发。', 'Triggers at 35% Health.')],
      [w('護盾量', '护盾量', 'Shield strength'), w('以該場戰鬥所受治療和護盾為基礎：50% → 40%。', '以本场战斗所受治疗和护盾为基础：50% → 40%。',
        'Uses healing and shielding received this combat: 50% → 40%.')],
      [w('護盾持續', '护盾持续', 'Shield duration'), w('6 秒 → 4 秒。', '6 秒 → 4 秒。', '6 s → 4 s.')],
    ),
    dec8: true,
  },
  DA_GlitterBomb19: rows([flatHealth, attackSpeed, w('熱潮倍率', '热度倍率', 'Hype multiplier')],
    [[2, '100', '10%', '1×'], [3, '150', '15%', '1.5×'], [4, '200', '20%', '2.5×'], [5, '350', '33%', '3×']], {
      intro: w('玩家戰鬥後，成員按 1～4 星累積 3／6／12／40 熱潮，每次參與擊殺再 +1。達到新的熱潮等級就領獎。',
        '玩家战斗后，成员按 1～4 星累积 3／6／12／40 热度，每次参与击杀再 +1。达到新的热度等级就领奖。',
        'After player combat, 1–4 star members give 3/6/12/40 Hype plus one per takedown. New Hype levels award loot.'),
    }),
  DA_Gwen19_UniqueTrait: unique(
    [condition, w('戰鬥開始後的前 12 秒，最強的關被霧包圍，普攻無法選中她。', '战斗开始后的前 12 秒，最强的格温被雾覆盖，普攻无法选中她。',
      'For the first 12 seconds of combat, mist makes your strongest Gwen untargetable by attacks.')],
    [effect, w('霧中的友軍獲得 10% 續戰力。', '雾中的友军获得 10% 伤害减免。', 'Allies in the mist get 10% Durability.')],
  ),
  DA_Heartsteel19: tiers([
    [1, w('成員依自己提供不同的全隊加成。', '成员依自己提供不同的全队加成。', 'Each member contributes their team bonus.')],
    [3, w('指定一位本命，強化該成員技能。', '指定一位本命，强化该成员技能。', 'Choose a champion as your Bias to upgrade their spell.')],
    [5, w('可再指定第二位本命。', '可再指定第二位本命。', 'Pick a second Bias.')],
    [7, w('心鋼成員額外獲得 120% 已啟動的心鋼加成。', '心钢成员额外获得 120% 已激活的心钢加成。',
      'Heartsteel units get an additional 120% of their active band bonuses.')],
  ], {
    notes: [
      [team, w('賽特 +75 生命、慨影 +7% 物攻、伊澤瑞爾 +10% 暴擊率、卡桑帝 +8 雙防、亞盧妮 +7% 魔攻、犽凝 +5% 全能吸血、亞菲利歐 +6% 攻速。',
        '瑟提 +75 生命值、凯隐 +7% 攻击力、伊泽瑞尔 +10% 暴击率、奎桑提 +8 双抗、亚萝妮 +7% 法强、永恩 +5% 全能吸血、厄斐琉斯 +6% 攻速。',
        'Sett +75 Health; Kayn +7% AD; Ezreal +10% crit chance; K’Sante +8 resists; Alune +7% AP; Yone +5% Omnivamp; Aphelios +6% Attack Speed.')],
      [bonus, w('心鋼徽章 +3% 續戰力；索娜以製作人選心鋼時，給予 +5% 治療與護盾效果。',
        '心钢纹章 +3% 伤害减免；娑娜以制作人选心钢时，给予 +5% 治疗和护盾效果。',
        'The emblem grants 3% Durability. Sona featuring Heartsteel grants 5% increased healing and shielding.')],
      [prismatic, quest],
    ],
  }),
  DA_Heavenscale19: tiers([
    [2, w('每級玩家等級 +2% 物攻／魔攻及 +2 物防／魔防。', '每级玩家等级 +2% 攻击力／法强及 +2 护甲／魔抗。', 'Per player level: +2% AD/AP and +2 Armor/MR.')],
    [3, w('每級玩家等級再 +2% 生命。', '每级玩家等级再 +2% 生命值。', 'Also gain 2% Health per player level.')],
    [4, w('選一張古風成員可裝備的卷軸；其中一張能開啟升至 11 級的路線。', '选一张古风成员可装备的卷轴；其中一张能开启升至 11 级的路线。',
      'Choose one of two equipable scrolls; one unlocks a route to level 11.')],
  ]),
  DA_Hitmaker19: rows([w('強化人數', '强化人数', 'Promoted'), w('額外物攻', '额外攻击力', 'Extra AD')], [[2, '1', '20%'], [4, '2', '40%']], {
    intro: w('成員基礎 +12% 物攻，優先強化裝備最多的棋子。',
      '成员基础 +12% 攻击力，优先强化装备最多的弈子。',
      'All Hitmakers get 12% AD. Extra power goes to the most equipped members.'),
  }),
  DA_Illbeats19: rows([w('可分配分貝', '可分配分贝', 'Decibels'), w('混音強化', '混音强化', 'Mix bonus')],
    [[2, '10', '—'], [3, '15 → 16', '—'], [4, '18', '+65% → +50%']], {
      intro: w('自行分配分貝決定加成。樂隊成員獲得全額，其他友軍分享 50% 的混音加成。',
        '自行分配分贝决定加成。乐队成员获得全额，其他友军获得 50% 的混音加成。',
        'Allocate Decibels in the mixer. Band members take the full mix; other allies get half.'),
      dec8: true,
    }),
  DA_IonicSpark19: rows([flatHealth, bonus], [
    [3, '100', w('粉絲信件回復 2% 生命並給 +7% 攻速。', '粉丝信件回复 2% 生命值并给 +7% 攻速。', 'Fan letters heal 2% Health and grant 7% Attack Speed.')],
    [5, '225', w('專屬禮物給物攻或魔攻：22% → 25%。', '专属礼物给攻击力或法强：22% → 25%。', 'Personal gifts give AD or AP: 22% → 25%.')],
    [7, '400', w('每打完 2 場玩家戰鬥，獲得金幣和消耗品。', '每打完 2 场玩家战斗，获得金币和消耗品。', 'Every two player combats, get gold and a consumable.')],
  ], {
    intro: w('粉絲每 4 秒給 Ionic Spark 成員送禮。', '粉丝每 4 秒给 Ionic Spark 成员送礼。', 'Ionic Spark members get a fan gift every 4 seconds.'),
    notes: [[prismatic, w('完成專屬任務後，粉絲會衝上舞台。', '完成专属任务后，粉丝会冲上舞台。', 'Complete the quest to bring the fans onto the stage.')]],
    dec8: true,
  }),
  DA_Janna19_UniqueTrait: unique(
    [effect, w('開戰時，最強的珍娜朝前方放出龍捲風，擊飛路徑上的敵人。', '开战时，最强的迦娜朝前方放出龙卷风，击飞路径上的敌人。',
      'At combat start, the strongest Janna sends a tornado forward that knocks up enemies along its path.')],
    [stars, w('1／2／3 星：擊飛 1.25／1.75／99 秒。', '1／2／3 星：击飞 1.25／1.75／99 秒。', 'Knock-up lasts 1.25/1.75/99 seconds at 1/2/3 stars.')],
  ),
  DA_Jazz19: rows([flatHealth, damageAmp], [[2, '1%', '1%'], [3, '1.5%', '1.5%'], [4, '2%', '1.75%']], {
    intro: w('每多一種已啟動的羈絆，全隊便得到下列加成；獨有羈絆不計。',
      '每多一种已激活的羁绊，全队便得到下列加成；独有羁绊不计。',
      'The whole team gets these bonuses per distinct active trait, excluding uniques.'),
  }),
  DA_Juggernaut19: rows([durability], [[2, '18%–25%'], [4, '28%–35%'], [6, '35%–48%']]),
  DA_KDA19: tiers([
    [3, w('POP/STARS：技能耗魔降低 10% → 8%。', 'POP/STARS：技能法力消耗降低 10% → 8%。', 'POP/STARS: Mana cost reduction 10% → 8%.')],
    [5, w('DRUM GO DUM：獲得 12% 生命的護盾，持續 8 秒。', 'DRUM GO DUM：获得 12% 生命值的护盾，持续 8 秒。', 'DRUM GO DUM: a 12% Health shield for 8 seconds.')],
    [7, w('VILLAIN：初始 +45% 攻速，8 秒內逐漸衰減。', 'VILLAIN：初始 +45% 攻速，8 秒内逐渐衰减。', 'VILLAIN: 45% Attack Speed, decaying over 8 seconds.')],
    [10, w('I’LL SHOW YOU：前面曲目的效果提高 25%。', 'I’LL SHOW YOU：前面曲目的效果提高 25%。', 'I’LL SHOW YOU: previous songs are 25% stronger.')],
    [13, w('WATCH ME：暈眩所有敵軍 0.8 秒。', 'WATCH ME：晕眩所有敌军 0.8 秒。', 'WATCH ME: stun all enemies for 0.8 seconds.')],
    [15, w('FIRESTARTER：8 秒內造成敵人最大生命 8% 的魔法傷害。', 'FIRESTARTER：8 秒内造成敌人最大生命值 8% 的魔法伤害。',
      'FIRESTARTER: 8% enemy max Health as magic damage over 8 seconds.')],
  ], {
    intro: w('門檻看上場 K/DA 成員的總星等，不看人數。開戰及 8 秒後啟動已解鎖曲目的效果。',
      '门槛看上场 K/DA 成员的总星级，不看人数。开战及 8 秒后激活已解锁歌曲的效果。',
      'Milestones use total fielded K/DA stars, not unit count. Songs trigger on combat start and again after 8 seconds.'),
    basis: 'stars',
    notes: [[prismatic, w('GIRLS：完成任務可讓 K/DA 成員升為 4 星。', 'GIRLS：完成任务可让 K/DA 成员升为 4 星。', 'GIRLS: after the quest, K/DA members ascend to 4 stars.')]],
    dec8: true,
  }),
  DA_Malzahar19_UniqueTrait: unique(
    [effect, w('五種稀有度的神祕樂器有機會在商店出現。每件讓全隊 +3% 魔攻，馬爾札哈獲得雙倍。',
      '五种稀有度的神秘乐器有机会在商店出现。每件让全队 +3% 法强，玛尔扎哈获得双倍。',
      'One instrument of each rarity can appear in the shop. Each adds 3% team AP, doubled on Malzahar.')],
    [w('解鎖巴龍納什', '解锁纳什男爵', 'Unlock Baron'), w('收齊 5 件不同樂器，並讓馬爾札哈累積造成 60,000 傷害。',
      '收齐 5 件不同乐器，并让玛尔扎哈累计造成 60,000 伤害。',
      'Collect all five instruments and have Malzahar deal 60,000 damage.')],
  ),
  DA_Manager19: tiers([
    [2, w('聚光燈位置的友軍 +6% 物攻及魔攻。', '聚光灯位置的友军 +6% 攻击力和法强。', 'Spotlight ally gains 6% AD and AP.')],
    [3, w('再回復 8 魔力。', '再回复 8 法力。', 'Also restores 8 Mana.')],
    [4, w('再產出 1 金幣。', '再产出 1 金币。', 'Also drops 1 gold.')],
  ], {
    intro: w('把友軍放在聚光燈格：開戰時和之後每 5 秒觸發一次。',
      '把友军放在聚光灯格：开战时和之后每 5 秒触发一次。',
      'Put an ally on the spotlight. It triggers at combat start and every 5 seconds thereafter.'),
  }),
  DA_MissFortune19_UniqueTrait: unique(
    [condition, w('計算全隊傷害作為分數，好運姐的傷害以 3 倍計入。', '计算全队伤害作为分数，厄运小姐的伤害以 3 倍计入。',
      'Team damage adds to the score; Miss Fortune contributes three times her damage.')],
    [effect, w('打破最高紀錄就會領到獎勵。', '打破最高纪录便能获得奖励。', 'Beat a high score to claim a prize.')],
  ),
  DA_Mosher19: rows([attackSpeed, w('全能吸血', '全能吸血', 'Omnivamp')], [[2, '20%', '8%'], [4, '35%', '10%'], [6, '55%', '12%']], {
    intro: w('損失的生命越多，成員的全能吸血越強；表內是基礎加成。',
      '损失的生命值越多，成员的全能吸血越强；表内是基础加成。',
      'Missing Health strengthens Omnivamp; the table gives the base bonuses.'),
  }),
  DA_MysticInstrument19: { basis: 'related', notes: [
    [w('附屬條目', '附属条目', 'Related entry'), w('神祕樂器是馬爾札哈「作曲」的收藏道具，並非獨立的人數羈絆。',
      '神秘乐器是玛尔扎哈「作曲」的收藏道具，并非独立的人数羁绊。',
      'Mystical Instruments belong to Malzahar’s Composer mechanic, not a separate unit-count trait.')],
    [effect, w('每件樂器讓全隊 +3% 魔攻，馬爾札哈獲得雙倍；集滿 5 件是解鎖巴龍納什的條件之一。',
      '每件乐器让全队 +3% 法强，玛尔扎哈获得双倍；集满 5 件是解锁纳什男爵的条件之一。',
      'Each instrument grants 3% team AP, doubled on Malzahar. All five are part of Baron’s unlock requirement.')],
  ] },
  DA_Nidalee19_UniqueTrait: unique(
    [w('施法', '施法', 'On cast'), w('奈德麗高於 75% 生命時，變成美洲獅並撲擊；其餘情況使用人形技能。',
      '奈德丽高于 75% 生命值时，变成美洲狮并扑击；其余情况使用人形技能。',
      'Casts above 75% Health turn Nidalee into a cougar and trigger her pounce; otherwise she casts the human spell.')],
    [w('變回人形', '变回人形', 'Return to human'), w('生命低於 50% 時跳離敵軍，變回人形。',
      '生命值低于 50% 时跳离敌军，变回人形。', 'Below 50% Health, jump away and return to human form.')],
  ),
  DA_Nunu19_UniqueTrait: unique(
    [team, w('全隊每秒回復 0.8% 最大生命。', '全队每秒回复 0.8% 最大生命值。', 'Allies recover 0.8% of max Health each second.')],
    [bonus, w('施放 6 次技能後進入迪斯可狂熱，給全隊 125% 攻速。', '施放 6 次技能后进入迪斯科狂热，给全队 125% 攻速。',
      'Six casts trigger Disco Fever, giving allies 125% Attack Speed.')],
  ),
  DA_OceanSong19: tiers([
    [3, w('1 件樂器；相鄰成員 +25% 攻速、每次回 5 魔力。', '1 件乐器；相邻成员 +25% 攻速、每次回 5 法力。',
      'One instrument; adjacent members get 25% Attack Speed and 5 Mana per tick.')],
    [5, w('2 件樂器；相鄰成員 +45% 攻速、每次回 9 魔力。', '2 件乐器；相邻成员 +45% 攻速、每次回 9 法力。',
      'Two instruments; adjacent members get 45% Attack Speed and 9 Mana per tick.')],
    [7, w('每 10 秒，海風替全體海灘流行樂成員回復 20% 生命和 30 魔力。',
      '每 10 秒，海风替全体海滩流行乐成员回复 20% 生命值和 30 法力。',
      'Every 10 seconds, the breeze restores 20% Health and 30 Mana to the band.')],
  ], {
    intro: w('相鄰友軍每 3 秒回復 2% 生命；相鄰的海灘流行樂成員還會增加攻速、每 3 秒回魔。',
      '相邻友军每 3 秒回复 2% 生命值；相邻的海滩流行乐成员还会增加攻速、每 3 秒回蓝。',
      'Adjacent allies heal 2% Health every 3 seconds; adjacent Beach Pop members also get Attack Speed and repeat Mana restoration.'),
  }),
  DA_Pentakill19: rows([offense, w('斬殺敵軍', '斩杀敌军', 'Enemies executed')], [[3, '15%', '2'], [5, '30% → 35%', '3'], [7, '35% → 40%', '4']], {
    intro: w('最先降到 10% 生命以下的敵軍會被斬殺並在原地變成友軍食屍鬼；成員也獲得物攻／魔攻。',
      '最先降到 10% 生命值以下的敌军会被斩杀并在原地变成友军食尸鬼；成员也获得攻击力／法强。',
      'The first few enemies below 10% Health are executed and replaced with allied ghouls. Pentakill units also gain AD/AP.'),
    notes: [[bonus, w('7 名：首名死亡的敵軍改為召出鐵處女。', '7 名：首名死亡的敌军改为召出铁处女。',
      'At seven, the first enemy to die summons the Iron Maiden instead.')], [prismatic, quest]],
    dec8: true,
  }),
  DA_Prodigy19: tiers([
    [2, w('成員回魔 2。', '成员回蓝 2。', 'Members get 2 Mana Regen.')],
    [3, w('成員回魔 3。', '成员回蓝 3。', 'Members get 3 Mana Regen.')],
    [4, w('成員回魔 5。', '成员回蓝 5。', 'Members get 5 Mana Regen.')],
    [5, w('成員回魔 6；生命最低的友軍獲得相當於成員技能傷害 10% 的治療。',
      '成员回蓝 6；生命值最低的友军获得相当于成员技能伤害 10% 的治疗。',
      'Members get 6 Mana Regen and heal the lowest-Health ally for 10% of their spell damage.')],
  ], {
    intro: w('全隊 +1 魔力回復；成員獲得較高數值。', '全队 +1 法力回复；成员获得更高数值。', 'The team gains 1 Mana Regen. Prodigies gain more.'),
  }),
  DA_Rakan19_UniqueTrait: unique(
    [stars, w('銳空為 1／2／3 星時，分別有 2／2／9 個可部署的分身。', '洛为 1／2／3 星时，分别有 2／2／9 个可部署的分身。',
      'Rakan gets 2/2/9 placeable clones at 1/2/3 stars.')],
    [effect, w('分身有銳空 50% 最大生命，造成 30% 傷害，並複製其成裝、光明道具及徽章。',
      '分身有洛 50% 最大生命值，造成 30% 伤害，并复制其成装、光明装备及纹章。',
      'Clones have 50% of Rakan’s max Health, deal 30% damage and copy completed items, Radiant items and emblems.')],
  ),
  DA_Rell19_UniqueTrait: unique(
    [condition, w('銳兒生命降至 50% 時騎上坐騎，1.5 秒內回滿生命；最大魔力減少 45。',
      '芮尔生命值降至 50% 时骑上坐骑，1.5 秒内回满生命值；最大法力减少 45。',
      'At 50% Health, Rell mounts, refills Health over 1.5 seconds and lowers max Mana by 45.')],
    [stars, w('騎乘時每第 3 次普攻以直線造成魔法傷害，為總雙防的 70%／105%／500%。',
      '骑乘时每第 3 次普攻以直线造成魔法伤害，为总双抗的 70%／105%／500%。',
      'Every third mounted attack deals line magic damage for 70%/105%/500% of her combined resists.')],
  ),
  DA_Renegade19: rows([
    w('暴擊率', '暴击率', 'Crit chance'), w('暴擊傷害', '暴击伤害', 'Crit damage'),
  ], [[2, '15%', '12%'], [3, '20%', '16%'], [4, '25%', '20%'], [5, '35%', '22%']], {
    intro: w('不世之才取得精準，並提升暴擊率及暴擊傷害。', '成员获得精准，并提升暴击率和暴击伤害。',
      'Members gain Precision, crit chance and crit damage.'),
    notes: [[bonus, w('5 名時，成員另有 10% 續戰力。', '5 名时，成员另有 10% 伤害减免。', 'At five, members also get 10% Durability.')]],
  }),
  DA_RnB19: tiers([
    [1, w('全隊受到的技能傷害減少 6%。', '全队受到的技能伤害减少 6%。', 'Allies take 6% less damage from abilities.')],
    [2, w('最強的梅爾與銳兒連結。銳兒代受梅爾 70% 的傷害；連結治療量為梅爾所造成傷害的 25%。',
      '最强的梅尔与芮尔连结。芮尔代受梅尔 70% 的伤害；连结治疗量为梅尔所造成伤害的 25%。',
      'The strongest Mel and Rell link. Rell takes 70% of damage aimed at Mel; link healing is 25% of Mel’s damage dealt.')],
  ]),
  DA_Seraphine19_IndieTrait: unique(
    [effect, w('每次戰鬥後，瑟菈紛招來一位追隨者，給你一張隨機棋子。',
      '每次战斗后，萨勒芬妮招来一位追随者，给你一张随机弈子。',
      'Seraphine recruits a follower after combat, granting a random champion.')],
    [bonus, w('養成第 1 名三星英雄可讓她進階為閃耀新星；達到 4 名則進階為超級巨星。',
      '养成第 1 名三星英雄可让她进阶为新星；达到 4 名则进阶为超级巨星。',
      'Your first three-star champion makes her a Rising Star; four make her a Superstar.')],
  ),
  DA_Seraphine19_RisingStarTrait: unique(
    [condition, w('本局將一名棋子升到三星，瑟菈紛便晉級為閃耀新星。', '本局将一名弈子升到三星，萨勒芬妮便晋级为新星。',
      'Three-star a champion this game to advance Seraphine to Rising Star.')],
    [effect, w('瑟菈紛的技能會升級，並給予一份特別訂閱者獎勵。', '萨勒芬妮的技能会升级，并给予一份特别订阅者奖励。',
      'Her ability upgrades and you receive a special subscriber reward.')],
  ),
  DA_Seraphine19_SuperstarTrait: unique(
    [condition, w('本局有 4 名英雄升到三星時，瑟菈紛會成為超級巨星。', '本局有 4 名英雄升到三星时，萨勒芬妮会成为超级巨星。',
      'Three-star four champions this game to make Seraphine a Superstar.')],
    [effect, w('解鎖瑟菈紛巨星形態的強化技能。', '解锁萨勒芬妮巨星形态的强化技能。', 'Unlocks Seraphine’s Superstar spell upgrade.')],
  ),
  DA_Sona19_UniqueTrait: unique(
    [condition, w('索娜上場時，選一個樂團來合作，她會取得該樂團的羈絆。', '娑娜上场时，选择一个乐团合作，她会取得该乐团的羁绊。',
      'When fielded, Sona chooses a featured band and gains its trait.')],
    [effect, w('索娜自身的額外物攻與攻速會轉為魔攻。', '娑娜自身的额外攻击力与攻速会转化为法强。', 'Sona converts her bonus AD and Attack Speed into AP.')],
  ),
  DA_Swiftstriker19: rows([w('每層攻速', '每层攻速', 'Attack speed per stack')], [[2, '5%'], [3, '8%'], [4, '15%'], [5, '22%']], {
    intro: w('全隊 +10% 攻速；迅捷先鋒每 2 秒再疊一層，最多 5 層。',
      '全队 +10% 攻速；迅捷先锋每 2 秒再叠一层，最多 5 层。',
      'Allies gain 10% Attack Speed. Swiftstrikers get a stack every 2 seconds, up to 5.'),
  }),
  DA_Teemo19_UniqueTrait: unique(
    [effect, w('超流行隊友每累積造成 2,500 傷害，或累積承受 2,500 傷害，就多存一份超流行熱潮。',
      '超流行队友每累计造成 2,500 伤害，或累计承受 2,500 伤害，就多存一份超流行热度。',
      'Each 2,500 damage a Hyperpop unit deals or takes stores extra Hype.')],
  ),
  DA_Trickshot19: rows([w('彈跳次數', '弹跳次数', 'Bounces'), w('上次傷害比例', '上次伤害比例', 'Previous hit')], [[2, '1', '22%'], [3, '1', '30%'], [4, '2', '30%']]),
  DA_TrueDamage19: rows([w('A 面：勝利', 'A 面：胜利', 'A-side: win'), w('B 面：敗場', 'B 面：败场', 'B-side: loss')], [
    [3, w('額外 18% 真實傷害；擊殺 +2、獲勝 +15 閃光。', '额外 18% 真实伤害；击杀 +2、获胜 +15 闪光。', '18% bonus true damage; +2 Bling per kill and +15 for winning.'),
      w('落敗 +20 閃光，B 面每次連敗再 +4；獲勝損失 20% 閃光。', '落败 +20 闪光，B 面每次连败再 +4；获胜损失 20% 闪光。', '+20 Bling on a loss, +4 per B-side loss streak. A win loses 20% of Bling.')],
    [5, w('額外 30% 真實傷害；擊殺 +4、獲勝 +20 閃光。', '额外 30% 真实伤害；击杀 +4、获胜 +20 闪光。', '30% bonus true damage; +4 Bling per kill and +20 for winning.'),
      w('每輪戰鬥後回復玩家 2 生命並給 2 經驗。', '每轮战斗后回复玩家 2 生命值并给 2 经验。', 'After each combat, heal 2 player Health and gain 2 XP.')],
  ], {
    intro: w('A 面打贏、B 面打輸才能累積閃光。每 4 回合可選兌獎或繼續累積。',
      'A 面打赢、B 面打输才能累积闪光。每 4 回合可选兑奖或继续累积。',
      'Win on A-side or lose on B-side to earn Bling. Every four rounds you can cash out or keep saving.'),
    notes: [[prismatic, w('完成任務後，成員額外造成 99% 真傷。A 面閃光加倍，B 面擊殺產出金幣。',
      '完成任务后，成员额外造成 99% 真实伤害。A 面闪光加倍，B 面击杀产出金币。',
      'Quest completion gives members 99% bonus true damage; A-side doubles Bling, B-side drops gold on kills.')]],
  }),
  DA_TwistedFate19_UniqueTrait: unique(
    [condition, w('逆命選最近的友軍當探戈舞伴，兩人獲得 15% 攻速。', '崔斯特选最近的友军当探戈舞伴，两人获得 15% 攻速。',
      'Twisted Fate pairs with his nearest ally; both get 15% Attack Speed.')],
    [effect, w('兩人造成傷害後，對敵人施加 3 秒的 1% 燃燒與 33% 重創。', '两人造成伤害后，对敌人施加 3 秒的 1% 灼烧和 33% 重伤。',
      'Their damage applies 1% Burn and 33% Wound for 3 seconds.')],
  ),
  DA_Virtuosos19: rows([damageAmp, bonus], [
    [2, '8%', w('被迷惑的敵軍造成傷害降低 10%。', '被迷惑的敌军造成伤害降低 10%。', 'Captivated enemies deal 10% less damage.')],
    [4, '20%', w('被迷惑的敵軍死亡時，玫瑰替一名古典樂成員回復 10% 生命。', '被迷惑的敌军死亡时，玫瑰替一名古典乐成员回复 10% 生命值。',
      'Roses from defeated captivated enemies heal one Classical unit for 10% Health.')],
    [6, '35%', w('被迷惑的敵軍死亡時有 15% 機率加入你的備戰區。', '被迷惑的敌军死亡时有 15% 概率加入你的备战区。',
      'Defeated captivated enemies have a 15% chance to join your bench.')],
  ], {
    intro: w('古典樂英雄以各自的方式迷惑敵人。每名敵軍被迷惑每滿 6 秒，成員的傷害增幅再 +1%。',
      '古典乐英雄以各自的方式迷惑敌人。每名敌军被迷惑每满 6 秒，成员的伤害增幅再 +1%。',
      'Classical champions each captivate differently. Every 6 seconds an enemy stays captivated adds one point of Damage Amp.'),
  }),
  DA_Zeri19_UniqueTrait: unique(
    [effect, w('每場戰鬥，最強的婕莉首次傷到每名敵人時，蝙蝠會偷取其 8% 物攻並轉給她。',
      '每场战斗，最强的泽丽首次伤到每名敌人时，蝙蝠会偷取其 8% 攻击力并转给她。',
      'The strongest Zeri steals 8% AD from each enemy the first time she damages that enemy in combat.')],
  ),
};
