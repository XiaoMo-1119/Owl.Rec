import { set19Equipment } from './tftSet19Equipment.ts';

// Set 19 names by exact Riot champion ID. Snapshot from Data Dragon 16.24.1,
// in zh_TW, zh_CN, en_US order; no catalog or image is downloaded by the view:
// https://ddragon.leagueoflegends.com/cdn/16.24.1/data/zh_TW/tft-champion.json
// https://ddragon.leagueoflegends.com/cdn/16.24.1/data/zh_CN/tft-champion.json
// https://ddragon.leagueoflegends.com/cdn/16.24.1/data/en_US/tft-champion.json
const set19Names: Readonly<Record<string, readonly [string, string, string]>> = {
  DA_19_Ahri: ["阿璃", "阿狸", "Ahri"],
  DA_AkaliKDA19: ["阿卡莉", "阿卡丽", "Akali"],
  DA_Akali_TrueDamage19: ["阿卡莉", "阿卡丽", "Akali"],
  DA_Alistar19: ["亞歷斯塔", "阿利斯塔", "Alistar"],
  DA_Alune19: ["亞盧妮", "拉露恩", "Alune"],
  DA_Amumu19: ["阿姆姆", "阿木木", "Amumu"],
  DA_Annie19: ["安妮", "安妮", "Annie"],
  DA_Aphelios19: ["亞菲利歐", "厄斐琉斯", "Aphelios"],
  DA_Ashe19: ["艾希", "艾希", "Ashe"],
  DA_Aurora19: ["歐羅拉", "阿萝拉", "Aurora"],
  DA_Bard19: ["巴德", "巴德", "Bard"],
  DA_BaronNashor19: ["巴龍納什", "纳什男爵", "Baron Nashor"],
  DA_Braum19: ["布郎姆", "布隆", "Braum"],
  DA_Briar19: ["布蕾爾", "贝蕾亚", "Briar"],
  DA_Camille19: ["卡蜜兒", "卡蜜尔", "Camille"],
  DA_DrMundo19: ["蒙多醫生", "蒙多医生", "Dr. Mundo"],
  DA_Draven19: ["達瑞文", "德莱文", "Draven"],
  DA_Ekko19: ["艾克", "艾克", "Ekko"],
  DA_Elise19: ["伊莉絲", "伊莉丝", "Elise"],
  DA_Evelynn19: ["伊芙琳", "伊芙琳", "Evelynn"],
  DA_Ezreal19: ["伊澤瑞爾", "伊泽瑞尔", "Ezreal"],
  DA_Galio19: ["加里歐", "加里奥", "Galio"],
  DA_Garen19: ["蓋倫", "盖伦", "Garen"],
  DA_Gnar19: ["吶兒", "纳尔", "Gnar"],
  DA_Gragas19: ["古拉格斯", "古拉加斯", "Gragas"],
  DA_Graves19: ["葛雷夫", "格雷福斯", "Graves"],
  DA_Gwen19: ["關", "格温", "Gwen"],
  DA_Illaoi19: ["伊羅旖", "俄洛伊", "Illaoi"],
  DA_Janna19: ["珍娜", "迦娜", "Janna"],
  DA_Jax19: ["賈克斯", "贾克斯", "Jax"],
  DA_Jhin19: ["燼", "烬", "Jhin"],
  DA_Jinx19: ["吉茵珂絲", "金克丝", "Jinx"],
  DA_KSante19: ["卡桑帝", "奎桑提", "K'Sante"],
  DA_Kaisa19: ["凱莎", "卡莎", "Kai'Sa"],
  DA_Karthus19: ["卡爾瑟斯", "卡尔萨斯", "Karthus"],
  DA_Katarina19: ["卡特蓮娜", "卡特琳娜", "Katarina"],
  DA_Kayle19: ["凱爾", "凯尔", "Kayle"],
  DA_Kayn19: ["慨影", "凯隐", "Kayn"],
  DA_Kennen19: ["凱能", "凯南", "Kennen"],
  DA_Kobuko19: ["柯布柯", "可酷伯", "Kobuko"],
  DA_LeeSin19: ["李星", "李青", "Lee Sin"],
  DA_Leona19: ["雷歐娜", "蕾欧娜", "Leona"],
  DA_Lillia19: ["莉莉亞", "莉莉娅", "Lillia"],
  DA_Locke19: ["洛克", "洛克", "Locke"],
  DA_Lucian19: ["路西恩", "卢锡安", "Lucian"],
  DA_Lulu19: ["露璐", "璐璐", "Lulu"],
  DA_Lux19: ["拉克絲", "拉克丝", "Lux"],
  DA_Malzahar19: ["馬爾札哈", "玛尔扎哈", "Malzahar"],
  DA_Mel19: ["梅爾", "梅尔", "Mel"],
  DA_MissFortune19: ["好運姐", "厄运小姐", "Miss Fortune"],
  DA_Mordekaiser19: ["魔鬥凱薩", "莫德凯撒", "Mordekaiser"],
  DA_Nasus19: ["納瑟斯", "内瑟斯", "Nasus"],
  DA_Neeko19: ["妮可", "妮蔻", "Neeko"],
  DA_Nidalee19: ["奈德麗", "奈德丽", "Nidalee"],
  DA_Nunu19: ["努努和威朗普", "努努和威朗普", "Nunu & Willump"],
  DA_Olaf19: ["歐拉夫", "奥拉夫", "Olaf"],
  DA_Pyke19: ["派克", "派克", "Pyke"],
  DA_Qiyana19: ["姬亞娜", "奇亚娜", "Qiyana"],
  DA_Rakan19: ["銳空", "洛", "Rakan"],
  DA_Rell19: ["銳兒", "芮尔", "Rell"],
  DA_RenataGlasc19: ["睿娜妲．格萊斯克", "烈娜塔·戈拉斯克", "Renata Glasc"],
  DA_Renekton19: ["雷尼克頓", "雷克顿", "Renekton"],
  DA_Samira19: ["煞蜜拉", "莎弥拉", "Samira"],
  DA_Senna19: ["姍娜", "赛娜", "Senna"],
  DA_Seraphine19_Indie: ["瑟菈紛", "萨勒芬妮", "Seraphine"],
  DA_Sett19: ["賽特", "瑟提", "Sett"],
  DA_Shyvana19: ["希瓦娜", "希瓦娜", "Shyvana"],
  DA_Smeech19: ["斯米奇", "史密奇", "Smeech"],
  DA_Sona19: ["索娜", "娑娜", "Sona"],
  DA_Swain19: ["斯溫", "斯维因", "Swain"],
  DA_Syndra19: ["星朵拉", "辛德拉", "Syndra"],
  DA_Taliyah19: ["塔莉雅", "塔莉垭", "Taliyah"],
  DA_Taric19: ["塔里克", "塔里克", "Taric"],
  DA_Teemo19: ["提摩", "提莫", "Teemo"],
  DA_Thresh19: ["瑟雷西", "锤石", "Thresh"],
  DA_Tibbers19: ["泰貝爾", "提伯斯", "Tibbers"],
  DA_Tristana19: ["崔絲塔娜", "崔丝塔娜", "Tristana"],
  DA_TwistedFate19: ["逆命", "崔斯特", "Twisted Fate"],
  DA_Varus19: ["法洛士", "韦鲁斯", "Varus"],
  DA_Vayne19: ["汎", "薇恩", "Vayne"],
  DA_Vi19: ["菲艾", "蔚", "Vi"],
  DA_Viego19: ["維爾戈", "佛耶戈", "Viego"],
  DA_Vladimir19: ["弗拉迪米爾", "弗拉基米尔", "Vladimir"],
  DA_Wukong19: ["悟空", "孙悟空", "Wukong"],
  DA_Xayah19: ["剎雅", "霞", "Xayah"],
  DA_Yasuo19: ["犽宿", "亚索", "Yasuo"],
  DA_Yone19: ["犽凝", "永恩", "Yone"],
  DA_Yorick19: ["約瑞科", "约里克", "Yorick"],
  DA_Yunara19: ["尤娜拉", "芸阿娜", "Yunara"],
  DA_Yuumi19: ["悠咪", "悠米", "Yuumi"],
  DA_Zac19: ["札克", "扎克", "Zac"],
  DA_Zeri19: ["婕莉", "泽丽", "Zeri"],
  DA_Ziggs19: ["希格斯", "吉格斯", "Ziggs"],
  DA_Zoe19: ["柔依", "佐伊", "Zoe"],
};

export function readableTftId(id: string) {
  return id.replace(/^(?:DA_(?:\d+_)?|TFT\d*_)(?:Item_)?/i, '')
    .replace(/^Item_/, '').replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').trim() || id;
}

export function tftBoardUnitName(id: string, setNumber?: number | null, language?: string) {
  const langIndex = language === 'zh-TW' ? 0 : language === 'zh-CN' ? 1 : language === 'en' ? 2 : null;
  if (langIndex !== null && (setNumber == null || setNumber === 19) && Object.hasOwn(set19Names, id)) {
    return set19Names[id][langIndex];
  }
  const suffix = setNumber && setNumber > 0 ? String(setNumber) : setNumber == null && /^DA_[A-Za-z_][A-Za-z0-9_]*19$/i.test(id) ? '19' : null;
  const normalized = /^DA_(?!\d+_)/i.test(id) && suffix && id.endsWith(suffix) ? id.slice(0, -suffix.length) : id;
  return readableTftId(normalized);
}

export function exactTftBoardUnitName(id: string, setNumber: number | null | undefined, language: string) {
  if (setNumber !== 19 || !Object.hasOwn(set19Names, id)) return null;
  const index = language === 'zh-TW' ? 0 : language === 'zh-CN' ? 1 : 2;
  return set19Names[id][index];
}

export function tftBoardEquipmentSet(championId: string, setNumber?: number | null) {
  // Some local final-board messages omit setCoreName. Recover it only for an
  // exact official archived Set 19 champion, never from an equipment name.
  return setNumber ?? (Object.hasOwn(set19Names, championId) ? 19 : null);
}

export function cachedTftBoardPortrait(base: string, championId: string, setNumber?: number | null) {
  if (!base || championId.length > 160 || !/^DA_[A-Za-z0-9_]+$/i.test(championId)) return null;
  // Archive or mismatched sets never receive art from the current official roster.
  const documentedSet = /^DA_(\d+)_/i.exec(championId)?.[1];
  if (documentedSet && documentedSet !== '19') return null;
  if (setNumber != null && setNumber !== 19) return null;
  if (setNumber == null && !documentedSet && !Object.hasOwn(set19Names, championId)
    && !/^DA_[A-Za-z_][A-Za-z0-9_]*19$/i.test(championId)) return null;
  return `${base.replace(/\/$/, '')}/tft-champion-icon/by-id/${encodeURIComponent(championId)}?set=19`;
}

export function cachedTftTraitIcon(base: string, file?: string | null) {
  return base && file && file.length <= 160 && !file.includes('..') && /^[\w.+-]+\.png$/i.test(file)
    ? `${base.replace(/\/$/, '')}/tft-trait-icon/${encodeURIComponent(file)}?cached=1`
    : null;
}

export function cachedTftBoardItemIcon(base: string, itemId: string, setNumber?: number | null) {
  if (!base || setNumber !== 19 || itemId.length > 160 || !/^(?:TFT\d*|DA)_[A-Za-z0-9_]+$/.test(itemId)) return null;
  return `${base.replace(/\/$/, '')}/tft-item-icon/by-id/${encodeURIComponent(itemId)}?set=19`;
}

/** Archived boards sometimes store the set but no patch. Use static Set 19 labels and artwork
 * only, not gameplay stats. A different recorded patch must never pick up this 19.1 snapshot. */
export function exactBoardEquipment(id: string, setNumber: number | null | undefined, gamePatch: string | null | undefined, language: string) {
  if (setNumber !== 19 || (gamePatch != null && gamePatch !== '19.1') || !Object.hasOwn(set19Equipment, id)) return null;
  const [slot, zhTW, zhCN, en] = set19Equipment[id];
  const name = language === 'zh-TW' ? zhTW : language === 'zh-CN' ? zhCN : en;
  // Atlas is 16 columns by 11 rows. CSS percentages are relative to the *remaining* span.
  return { name, position: `${(slot % 16) * 100 / 15}% ${Math.floor(slot / 16) * 100 / 10}%` };
}
