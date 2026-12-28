using System;
using System.IO;
using System.Linq;
using Stellar.Abstractions.Services;

namespace PassionTrace;

// Named presets and share codes (added for the toolkit, not part of the original PassionTrace).
// The input engine keeps reading cfg; a preset is copied into cfg when chosen and written back when the rules change.
internal sealed partial class InputHelper
{
	private enum NameFor
	{
		None,
		New,
		Copy,
		Rename
	}

	private readonly PresetStore presets = new PresetStore(Path.Combine(Path.GetDirectoryName(legacyPrefs)!, "InputHelper_presets.json"));

	private string[] presetNames = Array.Empty<string>();

	private string presetText = "";

	private string presetKey = "";

	private bool presetsBroken;

	private NameFor nameFor;

	private string nameText = "";

	private double deleteUntil;

	private Preset? ActivePreset => presets.Find(cfg.PresetId);

	private bool PresetReady => !presetsBroken && !invalidProfile && profileId > 0 && ActivePreset != null;

	private void PresetSay(string text)
	{
		presetText = text;
		panel?.MarkDirty();
	}

	private void PresetError(Exception ex)
	{
		api.Log.Warning("InputHelper preset: " + ex.Message);
		PresetSay("프리셋 파일을 읽거나 쓰지 못했어요");
	}

	private void RefreshNames()
	{
		presetNames = presets.Items.Select((Preset p) => p.Name).ToArray();
		panel?.MarkDirty();
	}

	// Called once after a character's settings are read: use its preset, or turn the settings made so far into one.
	private void BindPreset()
	{
		nameFor = NameFor.None;
		deleteUntil = 0.0;
		presetText = "";
		presetsBroken = false;
		try
		{
			presets.Reload();
			Preset? p = ActivePreset;
			if (p == null)
			{
				PresetData mine = PresetData.From(cfg);
				bool untouched = mine.Key() == PresetData.From(new Settings()).Key();
				// A deleted preset or a character without rules of its own falls back to the first one in the list.
				if (presets.Items.Count > 0 && (untouched || !string.IsNullOrEmpty(cfg.PresetId)))
				{
					p = presets.Items[0];
				}
				else
				{
					p = presets.Add(Tr.T("기본"), mine);
				}
			}
			if (p == null)
			{
				PresetSay($"프리셋은 {PresetStore.MaxCount}개까지예요");
			}
			else
			{
				p.Data.ApplyTo(cfg);
				bool changed = cfg.PresetId != p.Id;
				cfg.PresetId = p.Id;
				presetKey = p.Data.Key();
				if (changed)
				{
					Save();
				}
			}
		}
		catch (Exception ex)
		{
			// The character's own copy in cfg still works; only the preset buttons are off.
			presetsBroken = true;
			PresetError(ex);
		}
		RefreshNames();
	}

	// After every Save(): write the preset only if its own part changed, so flipping a feature switch
	// cannot overwrite an edit made meanwhile in another client.
	private void SyncPreset()
	{
		if (!PresetReady)
		{
			return;
		}
		PresetData data = PresetData.From(cfg);
		string key = data.Key();
		if (key == presetKey)
		{
			return;
		}
		try
		{
			if (presets.Update(cfg.PresetId!, data))
			{
				presetKey = key;
			}
			else
			{
				PresetSay("이 프리셋은 다른 곳에서 삭제됐어요");
			}
			RefreshNames();
		}
		catch (Exception ex)
		{
			PresetError(ex);
		}
	}

	private bool PresetBusy()
	{
		if (!editOpen)
		{
			return false;
		}
		PresetSay("조건 편집 창을 먼저 닫아 주세요");
		return true;
	}

	private void UsePreset(Preset p)
	{
		p.Data.ApplyTo(cfg);
		cfg.PresetId = p.Id;
		presetKey = p.Data.Key();
		ResetRoute();
		StartRepeat(cfg.Repeat);
		Save();
		RefreshNames();
	}

	private int PresetIndex()
	{
		return presets.Items.FindIndex((Preset p) => p.Id == cfg.PresetId);
	}

	private void PickPreset(int i)
	{
		if (!PresetReady || i < 0 || i >= presets.Items.Count || i == PresetIndex() || PresetBusy())
		{
			return;
		}
		string id = presets.Items[i].Id;
		nameFor = NameFor.None;
		deleteUntil = 0.0;
		try
		{
			presets.Reload();
			Preset? p = presets.Find(id);
			if (p == null)
			{
				PresetSay("이 프리셋은 다른 곳에서 삭제됐어요");
				RefreshNames();
				return;
			}
			UsePreset(p);
			PresetSay("");
		}
		catch (Exception ex)
		{
			PresetError(ex);
		}
	}

	private void AskName(NameFor what)
	{
		if (!PresetReady || PresetBusy())
		{
			return;
		}
		deleteUntil = 0.0;
		nameFor = what;
		nameText = what switch
		{
			NameFor.New => Tr.T("새 프리셋"),
			NameFor.Copy => PresetStore.CleanName(ActivePreset!.Name + Tr.T(" 복사")),
			_ => ActivePreset!.Name
		};
		PresetSay("");
	}

	private void ConfirmName()
	{
		if (!PresetReady || nameFor == NameFor.None || PresetBusy())
		{
			return;
		}
		string name = PresetStore.CleanName(nameText);
		if (name.Length == 0)
		{
			PresetSay("이름을 입력해 주세요");
			return;
		}
		try
		{
			if (nameFor == NameFor.Rename)
			{
				PresetSay(presets.Rename(cfg.PresetId!, name) ? "이름을 바꿨어요" : "이 프리셋은 다른 곳에서 삭제됐어요");
			}
			else
			{
				Preset? p = presets.Add(name, PresetData.From((nameFor == NameFor.New) ? new Settings() : cfg));
				if (p == null)
				{
					PresetSay($"프리셋은 {PresetStore.MaxCount}개까지예요");
				}
				else
				{
					UsePreset(p);
					PresetSay($"{p.Name} · 만들었어요");
				}
			}
			nameFor = NameFor.None;
			RefreshNames();
		}
		catch (Exception ex)
		{
			PresetError(ex);
		}
	}

	private void CancelName()
	{
		nameFor = NameFor.None;
		panel?.MarkDirty();
	}

	private void DeletePreset()
	{
		if (!PresetReady || PresetBusy())
		{
			return;
		}
		nameFor = NameFor.None;
		if (presets.Items.Count < 2)
		{
			PresetSay("마지막 프리셋은 지울 수 없어요");
			return;
		}
		if (Now >= deleteUntil)
		{
			deleteUntil = Now + 4000.0;
			PresetSay($"한 번 더 누르면 {ActivePreset!.Name} 삭제");
			return;
		}
		deleteUntil = 0.0;
		try
		{
			string name = ActivePreset!.Name;
			if (!presets.Remove(cfg.PresetId!) && presets.Find(cfg.PresetId) != null)
			{
				PresetSay("마지막 프리셋은 지울 수 없어요");
				RefreshNames();
				return;
			}
			if (presets.Items.Count > 0)
			{
				UsePreset(presets.Items[0]);
			}
			PresetSay($"{name} · 삭제했어요");
		}
		catch (Exception ex)
		{
			PresetError(ex);
		}
	}

	private void SharePreset()
	{
		if (!PresetReady)
		{
			return;
		}
		deleteUntil = 0.0;
		try
		{
			string code = PresetStore.Export(new Preset
			{
				Name = ActivePreset!.Name,
				Data = PresetData.From(cfg)
			});
			if (!Clip.Set(code))
			{
				PresetSay("복사하지 못했어요. 다시 눌러 주세요");
				return;
			}
			PresetSay((code.Length > 2000) ? $"공유 코드 복사됨 · {code.Length}자라 디스코드에는 파일로 보내세요" : "공유 코드 복사됨 · 채팅에 붙여 넣으세요");
		}
		catch (Exception ex)
		{
			PresetError(ex);
		}
	}

	private void PastePreset()
	{
		if (!PresetReady || PresetBusy())
		{
			return;
		}
		nameFor = NameFor.None;
		deleteUntil = 0.0;
		try
		{
			Preset? got = PresetStore.Import(Clip.Get());
			if (got == null)
			{
				PresetSay("복사한 내용에 올바른 공유 코드가 없어요");
				return;
			}
			Preset? p = presets.Add(got.Name, got.Data);
			if (p == null)
			{
				PresetSay($"프리셋은 {PresetStore.MaxCount}개까지예요");
				return;
			}
			UsePreset(p);
			PresetSay($"{p.Name} · 추가했어요");
		}
		catch (Exception ex)
		{
			PresetError(ex);
		}
	}

	private void AddRimuru()
	{
		if (!PresetReady || PresetBusy())
		{
			return;
		}
		nameFor = NameFor.None;
		deleteUntil = 0.0;
		try
		{
			Preset? p = presets.Add(Tr.T(RimuruPreset.Name), RimuruPreset.Create());
			if (p == null)
			{
				PresetSay($"프리셋은 {PresetStore.MaxCount}개까지예요");
				return;
			}
			UsePreset(p);
			PresetSay($"{p.Name} · 추가했어요");
		}
		catch (Exception ex)
		{
			PresetError(ex);
		}
	}

	private ColumnElement PresetUI()
	{
		return Col(
			Row(Txt(() => "프리셋", 70, strong: true), new DropdownElement(PresetIndex, () => presetNames, PickPreset, 310f)),
			Row(Btn("새로 만들기", () => AskName(NameFor.New), 104), Btn("복사", () => AskName(NameFor.Copy), 70), Btn("이름 바꾸기", () => AskName(NameFor.Rename), 104), new ButtonElement(() => Tr.T("삭제"), DeletePreset, null, null, () => Now < deleteUntil, 70f)),
			Row(Btn("공유 코드 복사", SharePreset, 180), Btn("공유 코드 붙여넣기", PastePreset, 180)),
			Row(Btn("리무루 프리셋 추가", AddRimuru, 180)),
			new ConditionalElement(() => nameFor != NameFor.None, Row(Txt(() => "이름", 50), new InputElement(() => nameText, delegate(string v)
			{
				nameText = v;
			}, 180f, delegate(string v)
			{
				nameText = v;
			}), Btn("확인", ConfirmName, 66), Btn("취소", CancelName, 66))),
			new ConditionalElement(() => presetText != "", Txt(() => presetText, 380)),
			new SeparatorElement());
	}
}
