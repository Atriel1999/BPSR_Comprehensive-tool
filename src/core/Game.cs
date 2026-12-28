using System;
using Panda.ZGame;
using ZUtil;

namespace PassionTrace;

internal sealed class Game
{
	private ZSkillInputMgr? owner;

	private int held;

	public void Release()
	{
		ZSkillInputMgr zSkillInputMgr = owner;
		if (zSkillInputMgr != null)
		{
			zSkillInputMgr.onUp(held);
			owner = null;
		}
	}

	public int TryPress(int id, Func<bool> valid, out int active, out bool result)
	{
		active = 0;
		result = false;
		ZEntity zEntity = ZSingleton<ZEntityMgr>.Instance?.MainEntity;
		if (zEntity == null)
		{
			return -1;
		}
		active = zEntity.GetSkillId();
		if (id != 231330)
		{
			return -3;
		}
		if (active != id && active != id / 100)
		{
			return -3;
		}
		ZSkillInputMgr zSkillInputMgr = zEntity.GetComponent<PlayerSkillInputComp>()?.SkillInputMgr;
		if (zSkillInputMgr == null)
		{
			return -4;
		}
		for (int i = 0; i < 2; i++)
		{
			int skillId = ((i == 0) ? id : (id / 100));
			int slotBySkillId = ZBattleUtils.GetSlotBySkillId(zEntity, skillId);
			if (slotBySkillId < 0)
			{
				continue;
			}
			int skillIdBySlot = ZBattleUtils.GetSkillIdBySlot(zEntity, slotBySkillId);
			if (skillIdBySlot == id || skillIdBySlot == id / 100)
			{
				if (!valid())
				{
					return -2;
				}
				held = slotBySkillId;
				owner = zSkillInputMgr;
				result = zSkillInputMgr.onPress(slotBySkillId);
				return slotBySkillId;
			}
		}
		return -5;
	}
}
