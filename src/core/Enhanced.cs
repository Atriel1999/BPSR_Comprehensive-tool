using System;
using System.Reflection;
using Il2CppSystem.Collections.Generic;
using Panda.ZGame;
using Panda.ZInput;
using UnityEngine;
using ZUtil;

namespace PassionTrace;

internal sealed class Enhanced
{
	private PlayerInputController? owner;

	private Action? release;

	public int Hits;

	public int? Mismatch;

	private string bindingReason = "binding_missing";

	private double next;

	private double up;

	private int count;

	private double Deadline
	{
		get
		{
			if (count != 0)
			{
				if (!Mismatch.HasValue)
				{
					return Math.Min(1350.0, Math.Max(1050.0, next - Observed + 112.0));
				}
				return 1600.0;
			}
			return 1050.0;
		}
	}

	public double Observed { get; private set; }

	private Action<float, bool>? Binding(ZInputManager input, int a)
	{
		int activeFirstSchemeId = input.GetActiveFirstSchemeId();
		if (activeFirstSchemeId != 1)
		{
			bindingReason = "scheme";
			return null;
		}
		bindingReason = "binding_missing";
		InputStateMachineService service = input.inputStateMachineService_?.TryCast<InputStateMachineService>();
		List<InputActionBindingKeyContext> inputBindingList = input.GetInputBindingList(activeFirstSchemeId, a);
		if (service == null)
		{
			bindingReason = "service_missing";
			return null;
		}
		if (inputBindingList == null)
		{
			return null;
		}
		for (int i = 0; i < inputBindingList.Count; i++)
		{
			List<InputActionBindingSingleContext> keyBoardElements = inputBindingList[i].KeyBoardElements;
			if (keyBoardElements == null)
			{
				continue;
			}
			for (int j = 0; j < keyBoardElements.Count; j++)
			{
				InputActionBindingSingleContext inputActionBindingSingleContext = keyBoardElements[j];
				if (inputActionBindingSingleContext.DeviceType != EInputDeviceType.Keyboard || inputActionBindingSingleContext.ElementId != 52)
				{
					continue;
				}
				PropertyInfo property = inputActionBindingSingleContext.GetType().GetProperty("Modifier");
				if (property != null && Convert.ToInt32(property.GetValue(inputActionBindingSingleContext)) > 0)
				{
					continue;
				}
				InputKey key = new InputKey(inputActionBindingSingleContext.DeviceType, inputActionBindingSingleContext.ElementId);
				return delegate(float time, bool down)
				{
					if (down)
					{
						service.OnKeyDown(key, time);
					}
					else
					{
						service.OnKeyUp(key, time);
					}
				};
			}
		}
		return null;
	}

	public void Begin(double now)
	{
		Release();
		Mismatch = null;
		Hits = (count = 0);
		Observed = now;
		next = now + 669.0;
	}

	public void Release()
	{
		PlayerInputController? playerInputController = owner;
		Action action = release;
		owner = null;
		release = null;
		if (playerInputController != null)
		{
			action?.Invoke();
		}
	}

	public void Tick(Burst b, Func<double> clock, Action<string> log, Action<int> pressed)
	{
		ZEntity zEntity = ZSingleton<ZEntityMgr>.Instance?.MainEntity;
		int num = zEntity?.GetSkillId() ?? 0;
		bool flag = num == 2332 || num == 233230;
		double num2 = clock();
		if (owner != null)
		{
			if (flag && num2 < up && ZSingleton<ZInputManager>.Instance?.GetButton(InputActionIds.Skill3) == true)
			{
				Hits++;
			}
			if (num2 >= up || !flag)
			{
				Release();
				log("action10_release_returned");
				next = Math.Max(Observed + 938.0, clock() + 25.0);
				if (!flag || count >= 2)
				{
					b.Reset();
				}
			}
		}
		else
		{
			if (!flag && count == 0 && num2 - Observed < 250.0)
			{
				return;
			}
			if (num2 - Observed > Deadline || !flag)
			{
				log((!flag) ? "left" : "expired");
				b.Reset();
			}
			else
			{
				if (zEntity == null || num2 < next)
				{
					return;
				}
				ZInputManager instance = ZSingleton<ZInputManager>.Instance;
				PlayerInputController instance2 = ZSingleton<PlayerInputController>.Instance;
				ZSkillInputMgr zSkillInputMgr = zEntity.GetComponent<PlayerSkillInputComp>()?.SkillInputMgr;
				if (instance == null || instance2 == null || zSkillInputMgr == null)
				{
					log("missing_input");
					return;
				}
				int skill = InputActionIds.Skill3;
				if (skill != 10)
				{
					log("missing_action10");
					b.Reset();
					return;
				}
				NewInputAction newInputAction = instance.InputActionService?.GetAction(skill);
				if (newInputAction == null || newInputAction.ActionId != skill || newInputAction.InputActionDefine?.ActionName != "Skill3" || newInputAction.ActionProcessor == null)
				{
					log("missing_skill3");
					b.Reset();
					return;
				}
				int num3 = 5;
				int skillIdBySlot = ZBattleUtils.GetSkillIdBySlot(zEntity, num3);
				bool flag2 = skillIdBySlot == 2313 && count == 1 && Hits > 0 && num2 - Observed >= 1150.0;
				if (skillIdBySlot != 2332 && skillIdBySlot != 233230)
				{
					if (count == 1)
					{
						Mismatch = skillIdBySlot;
					}
					if (!flag2)
					{
						log("no");
						return;
					}
				}
				if ((Application.isFocused && Input.GetKey(KeyCode.Alpha4)) || instance.GetButton(skill))
				{
					log("physical_4");
					return;
				}
				bool isAttackPress = instance2.IsAttackPress;
				int attackPressIdx = instance2.AttackPressIdx;
				if (zSkillInputMgr.IsPress || (isAttackPress && attackPressIdx != 3))
				{
					log("other");
					return;
				}
				if (isAttackPress && (instance.GetButton(InputActionIds.Skill1) || instance.GetButton(InputActionIds.Skill2) || instance.GetButton(InputActionIds.Skill4)))
				{
					log("held_skill_ctrl3");
					return;
				}
				Action<float, bool> send = Binding(instance, skill);
				if (send == null)
				{
					log(bindingReason);
					b.Reset();
					return;
				}
				if (flag2)
				{
					int skillId = zEntity.GetSkillId();
					if (skillId != 2332 && skillId != 233230)
					{
						log("left");
						b.Reset();
						return;
					}
					if (ZBattleUtils.GetSkillIdBySlot(zEntity, num3) != 2313)
					{
						return;
					}
				}
				double num4 = clock();
				if (num4 - Observed > Deadline)
				{
					log("expired");
					b.Reset();
					return;
				}
				owner = instance2;
				release = delegate
				{
					send(Time.unscaledTime, arg2: false);
				};
				up = num4 + (double)((count == 0) ? 230 : 120);
				count++;
				send(Time.unscaledTime, arg2: true);
				pressed(num3);
			}
		}
	}
}
