namespace Riftbound.CardCatalog;

// Explicitly reviewed CN corrections. Keep the acquired snapshot unchanged;
// the runtime catalog and its identity use the applicable official wording.
internal static class ReviewedCardErrata
{
    // UNL errata version 260403, DOC-10-P003-B005/B006/B007.
    // https://cdn.playloltcg.com/lol/2026/04/2026-04-15/破限系列_勘误汇总_260403.pdf
    // SHA-256: 1dbb6a746d334390617e121cc0281a0bf606d7729e0a5dcf60f9ddcff14f775f
    internal static string EffectiveText(long id, string cardNo, string printedText) => id == 33166 && cardNo == "SFD·084/221"
        ? "当你打出我时，你可以选择摧毁一件友方装备。若如此做，则在本回合内，你可以选择从手牌中打出一件法力费用不高于{{7}}的装备，无视其法力费用（仍需支付所有符能费用）。"
        : id == 34615 && cardNo == "UNL-081/219"
        ? "{{待命}}（支付{{A}}正面朝下放置此牌，之后可支付{{0}}将其当作反应牌打出。）\n"
            + "{{瞬息}}（在我控制者的下个开始阶段开始时，结算得分之前将我摧毁。）\n"
            + "当你打出我时，在此处打出两名“映像”。然后进行一次：它们变为我的复制体。"
        // CN DOC-12 p3, SFD errata 260114; current API errata agrees.
        // SHA256 13ef6ec857b2b7d693d0e83f388c37f02a87bfb08886676e70e6bd69f8e7935d.
        : id == 33075 && cardNo == "SFD·003/221"
            ? "{{迅捷}}（可在你的回合或法术对决中打出。）\n{{回响1}}（你可以选择支付此额外费用，以重复此法术效果。）\n让一名单位本回合内获得{{强攻2}}。（如果它是进攻方，则{{S}}+2。）"
        // CN SFD official FAQ 260114, p11: Kato cannot choose itself.
        // SHA256 d0b1e139a35e5bced809bf5656789b019692e07880d0265e99f9bd11d8179f01.
        : id == 33198 && cardNo == "SFD·112/221"
            ? printedText.Replace("让一名友方单位在本回合内获得我的关键词", "让另一名友方单位在本回合内获得我的关键词", StringComparison.Ordinal)
        // CN SFD errata 260114, PDF p5 (same SHA256 as SFD003 above).
        // All places, armaments only; preserve the acquired API snapshot.
        : (id == 33131 && cardNo == "SFD·054/221" || id == 33132 && cardNo == "SFD·054a/221")
            ? printedText.Replace("你手牌中的每一件武装都获得{{灵便}}。", "你各处的武装都获得{{灵便}}。", StringComparison.Ordinal)
        // 国服 DOC-16《符文战场》勘误汇总 1028，第 1–5、8、10–12 页。
        // 颜色与横置符号按 2026-10-12 同编号官方 errata 字段，腕豪三种印次均为任意符能。
        : id == 31325 && cardNo == "OGN·107/298"
            ? "当我进攻时，你可以选择支付{{蓝色}}，以此从你的手牌中正面朝上打出一张带有{{待命}}技能的卡牌，无视费用。如果其为单位，则将其打出到此处。"
        : id == 31256 && cardNo == "OGN·044/298"
            ? "你可以选择支付{{绿色}}，作为打出我的额外费用。\n"
                + "当你打出我时，如果你支付了该额外费用，则抽一张牌。"
        : id == 31326 && cardNo == "OGN·108/298"
            ? "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n"
                + "选择一名友方单位。本回合内，将其战力提升至与另一名友方单位战力相同。"
        : id == 31209 && cardNo == "OGN·005/298"
            ? "{{迅捷}}（可在你的回合或法术对决中打出。）\n"
                + "对战场上的一名单位造成 3 点伤害。如果该单位被此法术摧毁，则进行一次：抽一张牌。"
        : id == 31500 && cardNo == "OGN·258/298"
            ? "移动一名敌方单位。然后进行一次：在该单位终点位置处选择另一名敌方单位。让这两名单位相互以自身战力给对方造成伤害。"
        : id == 31355 && cardNo == "OGN·131/298"
            ? "当我进攻时，如果此处有处于活跃状态的敌方单位，则让我在本回合内{{S}}+2。"
        : id == 31599 && cardNo == "OGS·020/024"
            ? "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）\n"
                + "选择一名友方单位。本回合内，在该单位下次被摧毁时，改为移除其所受伤害、将其变为休眠状态、并将其召回。（把该单位送回基地，此行动不算作移动。）"
        : id == 31365 && cardNo == "OGN·141/298"
            ? "当你打出我时，给予最多两名其他友方单位增益。（每名未拥有增益的单位获得一个{{S}}+1增益。）"
        : id == 31462 && cardNo == "OGN·224/298"
            ? "{{迅捷}}（可在你的回合或法术对决中打出。）\n"
                + "你可以选择摧毁最多一件装备。抽一张牌。"
        : id == 31532 && cardNo == "OGN·287/298"
            ? "当你征服此处时，你必须回收一枚你的符文。（此行动不会做出任何选择。）"
        : (id == 31512 && cardNo == "OGN·269/298" || id == 31567 && cardNo == "OGN·310/298" || id == 31568 && cardNo == "OGN·310*/298")
            ? "如果一名拥有增益且受你控制的单位被摧毁，则你可以选择支付{{A}}、让我变为休眠状态并消耗该单位身上的增益，以此改为移除该单位所受伤害，让其进入休眠状态，并将其召回。（把该单位送回基地，此行动不算作移动。）\n"
                + "当你征服一处战场时，让我变为活跃状态。"
        : id == 31537 && cardNo == "OGN·292/298"
            ? "每回合首次，当玩家将此处的一名友方单位选为法术目标时，该玩家抽一张牌。"
        : id == 31433 && cardNo == "OGN·199/298"
            ? "{{待命}}（支付{{A}}正面朝下放置此牌，之后可支付{{0}}将其当作反应牌打出。）\n"
                + "当你打出我时，你可以选择一名在其他位置受你控制的单位。把我移动到其所在位置，将其移动到我原来的位置。"
        : id == 31229 && cardNo == "OGN·023/298"
            ? "弃置一张手牌，{{横置}}：选择一名友方单位。本回合内，当它下次被摧毁时，你可以选择支付{{红色}}，以此改为移除其所受伤害、让其进入休眠状态、并将其召回。（把该单位送回基地，此行动不算作移动。）"
        // CN official 2026-10-16 catalog, exact record 31240 / OGN·032.
        // The errata limits the delayed passive to this turn (core 392).
        : id == 31240 && cardNo == "OGN·032/298"
            ? "{{横置}}：本回合内你打出的下一个法术造成的伤害+1（每段伤害都+1）。"
        // CN official card-catalog refresh 2026-10-16, OGN·181 errata:
        // the target is any face-down card, not a face-up card with Standby.
        : id == 31411 && cardNo == "OGN·181/298"
            ? "{{横置}}：让另一张友方装备、单位或正面朝下的卡牌返回其所属的手牌。"
        // CN OGN errata, 蔚 - 铲除者: recycling is the activation cost (CN 417.3).
        : (id == 31244 && cardNo == "OGN·036/298" || id == 34840 && cardNo == "ARC-001/006")
            ? "{{游走}}（我可以向其他战场进行移动。）\n从你的废牌堆回收一张卡牌：给予我在本回合内{{S}}+1。"
        : (id == 31473 && cardNo == "OGN·235/298" || id == 33346 && cardNo == "SFD·237/221"
            || id == 33347 && cardNo == "SFD·237*/221")
            // Current CN DOC-16-P005-B003, SHA256 1e8fc5c52f1c98a4b7d759e4c048f11cfae882ce87826bf87a86bc475c26036c.
            ? printedText.Replace("每当你回收任意数量的卡牌时", "每当你将任意数量的卡牌回收到自己的主牌堆时", StringComparison.Ordinal)
        // CN31291 current official API errata, scoped readback 2026-10-27.
        // searchCardCraftWeb canonical record SHA256 9e24c68a21f2856661cd54d8cacd0f8ccd8e799576cf89d50cb0357a40c0a5cd.
        // Publication/effective dates are not supplied by the API; full applicability remains UNKNOWN.
        : id == 31291 && cardNo == "OGN·077/298"
            ? "{{待命}}（支付{{A}}正面朝下放置此牌，之后可支付{{0}}将其当作反应牌打出。）\n"
                + "如果一名友方单位被摧毁，则改为将此牌摧毁。移除该单位所受伤害，让其进入休眠状态，并将其召回。（把该单位送回基地，此行动不算作移动。）"
        // Exact CN33242/33243 official API errata read back 2026-10-28;
        // record SHA256 e1ec54e9db895c0207af923215b954b0aef2852b74a4b6c08b20abd906a7777a /
        // 71b538e24f27a078c7a092e2a61508ac274074bd27fa744b1e292ef0f4d96a7a.
        // CN356.4.c quotes the same mandatory component reduction.
        : (id == 33242 && cardNo == "SFD·149/221" || id == 33243 && cardNo == "SFD·149a/221")
            ? "当你打出我时，弃置一张手牌，然后抽两张牌。\n你支付的可选额外费用，其费用减少{{1}}或{{A}}。"
        // CN VEN errata, pp. 4-5 and 7-8, acquired 2026-11-03.
        // https://cdn.playloltcg.com/lol/2026/07/2026-07-24/9fe1f19110dd4678a6ad7bd96e791bba.pdf
        // SHA256 425625f2e1a0747358ac23f3f700cae813922fba4ee7b7455343038a1621bb5b.
        : id == 37983 && cardNo == "VEN·044"
            ? printedText.Replace("则你下一张卡牌的费用减少", "则你在本回合内打出的下一张卡牌的费用减少", StringComparison.Ordinal)
        : id == 37986 && cardNo == "VEN·034"
            ? printedText.Replace("{{反应}}（可在你的回合或法术对决中打出。）", "{{反应}}（可在任意时机打出，甚至先于其他法术和技能的结算。）", StringComparison.Ordinal)
        : id == 37773 && cardNo == "VEN·079"
            ? printedText.Replace("选择此处一名战力大于我的单位", "选择此处的一名单位", StringComparison.Ordinal)
        // CN Radiance errata, p. 1, effective 2026-10-16; acquired 2026-11-15.
        // https://cdn.playloltcg.com/lol/2026/10/2026-10-10/ade3c71d000c4dd0abf978d5d48b24ef.pdf
        // SHA256 8643a1f637346c94bc2b716c8773611136af30338cc0b49a87c1126b2e31de73.
        : id == 39580 && cardNo == "RAD·081/167"
            ? printedText.Replace("给予另一名友方单位", "给予一名友方单位", StringComparison.Ordinal)
        // Official Radiance erratum and its localized text, acquired 2026-10-28:
        // radiance-rule-authorities/source-snapshot.json, sources[3].localizedBodyHtml
        // (GLOBAL-SUPPLEMENT-14; supplemental to the prevailing CN rules).
        // Preserve the rest of the face, including the on-play legend instruction.
        : id == 39675 && cardNo == "RAD·167/167"
            ? printedText.Replace("选择三名不同的传奇", "选择最多三名不同的传奇", StringComparison.Ordinal)
            : printedText;
}
