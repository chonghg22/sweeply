using System.IO;
using System.Windows;
using System.Windows.Controls;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>
/// 정리 전 확인(초안 2-clean-confirm): 무엇을 · 어디로(바로 삭제 / 휴지통 비우기 = 영구) · 얼마나.
/// 기본 단추는 '정리하기'(Enter), Esc · '취소'는 아무것도 하지 않는다.
/// '주의' 항목과 휴지통 비우기가 들어 있으면 경고를 보여 준다.
/// </summary>
public sealed class CleanConfirmDialog : UserControl
{
    public CleanConfirmDialog(CleanPlan plan, Action<bool> close)
    {
        var body = new StackPanel { Margin = new Thickness(26, 26, 26, 20) };
        body.Children.Add(T($"{Sizes.Format(plan.TotalBytes)}를 정리할까요?", "Subtitle").M(0, 0, 0, 6));
        body.Children.Add(T("Sweeply가 아래 항목을 지워요. 정리가 끝나면 비운 양과 건너뛴 항목을 알려 드려요.", "Body").Fg("TextFillColorSecondaryBrush").M(0, 0, 0, 14));

        var table = new StackPanel();
        foreach (var r in plan.Rows)
        {
            var name = H(Glyph(Glyphs.For(r.Category), 16).M(0, 0, 12, 0), T(r.Title, "BodyStrong"), T($"  {r.Count}개", "Secondary").VCenter());
            if (r.HasCaution && !r.IsRecycleBin) name.Children.Add(Tag("주의"));
            var where = r.IsRecycleBin ? Tag("휴지통 비우기 · 영구", "critical") : Tag("바로 삭제", "neutral");
            where.Margin = new Thickness(0, 0, 16, 0);
            var size = T(Sizes.Format(r.Bytes), "SizeText");
            size.MinWidth = 64;
            var row = Row(null, name, H(where, size), 0);
            row.Margin = new Thickness(14, 9, 14, 9);
            table.Children.Add(row);
            table.Children.Add(Divider());
        }
        string split = plan.IncludesRecycleBin
            ? $"바로 삭제 {Sizes.Format(plan.DeleteBytes)} · 휴지통 비우기 {Sizes.Format(plan.RecycleBinBytes)}   "
            : "";
        var totalRow = Row(null, T("모두 합쳐", "BodyStrong"), H(T(split, "Secondary").VCenter(), T(Sizes.Format(plan.TotalBytes), "SizeText", 16)), 0);
        totalRow.Margin = new Thickness(14, 10, 14, 10);
        table.Children.Add(totalRow);
        body.Children.Add(Common.TableBox(table).M(0, 0, 0, 12));

        if (plan.IncludesRecycleBin)
            body.Children.Add(InfoBar("", "휴지통 비우기가 들어 있어요. 휴지통의 파일은 영구히 지워지고 되돌릴 수 없어요.", "critical"));
        if (plan.IncludesCaution)
        {
            string names = string.Join(", ", plan.CautionNames.Take(3)) + (plan.CautionNames.Count > 3 ? $" 외 {plan.CautionNames.Count - 3}개" : "");
            body.Children.Add(InfoBar("", $"'주의' 항목({names})이 들어 있어요. 다음에 쓸 때 다시 내려받거나 만들어야 해요.", "caution"));
        }
        body.Children.Add(InfoBar("", "캐시 · 임시 파일은 휴지통을 거치지 않고 바로 지워요. 사용 중인 파일은 건너뛰어요. 브라우저를 닫으면 더 많이 지울 수 있어요.", "neutral"));

        var ok = Btn("정리하기", "\uE74D", accent: true).Named("정리하기");
        ok.IsDefault = true;
        ok.Click += (_, _) => close(true);
        var cancel = Btn("취소").Named("취소");
        cancel.Click += (_, _) => close(false);
        Content = Common.Dialog(body, ok, cancel);
    }
}

/// <summary>큰 파일 → 휴지통 확인. 기본 단추는 '휴지통으로 이동'.</summary>
public sealed class TrashConfirmDialog : UserControl
{
    public TrashConfirmDialog(TrashPlan plan, Action<bool> close)
    {
        var body = new StackPanel { Margin = new Thickness(26, 26, 26, 20) };
        body.Children.Add(T($"파일 {plan.Files.Count}개({Sizes.Format(plan.TotalBytes)})를 휴지통으로 옮길까요?", "Subtitle").M(0, 0, 0, 6));
        body.Children.Add(T("휴지통에서 언제든 되돌릴 수 있어요. 디스크 공간은 휴지통을 비워야 생겨요.", "Body").Fg("TextFillColorSecondaryBrush").M(0, 0, 0, 14));

        var table = new StackPanel();
        foreach (var f in plan.Files.Take(8))
        {
            var name = V(T(f.Name, "BodyStrong").Tip(f.Name), T(Path.GetDirectoryName(f.Id) ?? "", "Secondary").Tip(f.Id));
            var row = Row(Glyph(Glyphs.ForFile(f.Name), 16, "TextFillColorSecondaryBrush"), name, T(Sizes.Format(f.Size), "SizeText"), 12);
            row.Margin = new Thickness(14, 8, 14, 8);
            table.Children.Add(row);
            table.Children.Add(Divider());
        }
        if (plan.Files.Count > 8)
        {
            table.Children.Add(T($"외 {plan.Files.Count - 8}개 · {Sizes.Format(plan.Files.Skip(8).Sum(f => f.Size))}", "Secondary").M(14, 8, 14, 8));
            table.Children.Add(Divider());
        }
        var totalRow = Row(null, T("모두 합쳐", "BodyStrong"), T(Sizes.Format(plan.TotalBytes), "SizeText", 16), 0);
        totalRow.Margin = new Thickness(14, 10, 14, 10);
        table.Children.Add(totalRow);
        body.Children.Add(Common.TableBox(table).M(0, 0, 0, 12));
        body.Children.Add(InfoBar("", "휴지통이 꺼져 있거나 파일이 휴지통 크기보다 크면 옮기지 않고 건너뛰어요. 영구 삭제로 바꾸지 않아요.", "neutral"));

        var ok = Btn("휴지통으로 이동", "\uE74D", accent: true).Named("휴지통으로 이동");
        ok.IsDefault = true;
        ok.Click += (_, _) => close(true);
        var cancel = Btn("취소").Named("취소");
        cancel.Click += (_, _) => close(false);
        Content = Common.Dialog(body, ok, cancel);
    }
}

internal static class Glyphs
{
    public static string For(JunkCategory c) => Look(c).Glyph;

    /// <summary>분류마다 아이콘 · 색(디자인 초안 A · B의 분류 색)</summary>
    public static (string Glyph, string Color) Look(JunkCategory c) => c switch
    {
        JunkCategory.browserCaches => ("", "#1C7ED6"),
        JunkCategory.appCaches => ("", "#7048E8"),
        JunkCategory.shaderCache => ("", "#E64980"),
        JunkCategory.thumbnailCache => ("", "#12B886"),
        JunkCategory.crashDumps => ("", "#F76707"),
        JunkCategory.tempFiles => ("", "#4C6EF5"),
        JunkCategory.webCache => ("", "#868E96"),
        JunkCategory.developerCaches => ("", "#F59F00"),
        JunkCategory.systemItems => ("", "#15AABF"),
        JunkCategory.recycleBin => ("", "#ADB5BD"),
        JunkCategory.virtualDisks => ("", "#7950F2"),
        _ => ("", "#868E96"),
    };

    public static string ForFile(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".iso" or ".img" => "\uE958",
        ".vhd" or ".vhdx" or ".vmdk" => "\uEDA2",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".wmv" => "\uE714",
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "\uE7B8",
        ".exe" or ".msi" or ".msix" => "\uECAA",
        ".jpg" or ".png" or ".psd" or ".raw" or ".heic" => "\uEB9F",
        _ => "\uE8A5",
    };
}
