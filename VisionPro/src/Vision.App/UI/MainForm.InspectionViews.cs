using VisionPro.Security;

namespace VisionPro
{
    internal sealed partial class MainForm
    {
        /// <summary>清除最近生產工件的結果、定位與歷史捷徑。</summary>
        private void ClearProductionResult()
        {
            _lastProductionRequestId = null;
            _productionView.Clear();
            _productionResult.Clear();
        }

        /// <summary>以目前生產結果的 Request ID 查詢唯一已保存紀錄。</summary>
        private async Task OpenProductionHistoryAsync()
        {
            if(_job is not null || _lastProductionRequestId is not { } id)
            {
                return;
            }
            Require(SecurityPermission.View);
            ClearHistoryFilterInputs();
            _historyRequest.Text = id.ToString("D");
            _tabs.SelectedTab    = _historyPage;
            await RefreshHistoryAsync(new ResultRepository.Filter(RequestId: id), 0, recount: true);
        }

        /// <summary>將同一影像平面的全圖、選取區域及局部畫布連動。</summary>
        private sealed class InspectionView
        {
            /// <summary>依全圖選取的影像像素範圍顯示局部。</summary>
            private readonly ImageCanvas _detail;
            /// <summary>顯示可定位的儲存結果區域；手動選區時清除選取。</summary>
            private readonly ComboBox    _findings;
            /// <summary>顯示局部像素座標或未選取時的操作提示。</summary>
            private readonly Label       _hint;

            /// <summary>持有目前影像與游標讀值，同時作為局部畫布的來源。</summary>
            private readonly ImageCanvas _overview;

            /// <summary>連接區域選單及全圖點選；只在讀取授權有效時處理操作。</summary>
            internal InspectionView(MainForm owner, ImageCanvas overview, ImageCanvas detail, ComboBox findings, Label hint)
            {
                (_overview, _detail, _findings, _hint) = (overview, detail, findings, hint);
                detail.SetReviewSource(overview);

                findings.SelectionChangeCommitted += (_, _) => owner.Safe(() =>
                {
                    owner.Require(SecurityPermission.View);

                    if(findings.SelectedItem is FindingChoice choice)
                    {
                        Select(choice.Region, choice.Rejected, choice.Text);
                    }
                });

                overview.MouseClick += (_, args) =>
                {
                    if(args.Button != MouseButtons.Left)
                    {
                        return;
                    }

                    owner.Safe(() =>
                    {
                        owner.Require(SecurityPermission.View);
                        SelectAt(args.Location);
                    });
                };
            }

            /// <summary>清除全圖及對應的局部定位和選單。</summary>
            internal void Clear()
            {
                _overview.SetImage(null);
                ResetFindings();
            }

            /// <summary>只載入實際產生畫面疊圖的工具區域，避免誤套到原圖或其他工具。</summary>
            internal void LoadFindings(InspectionRecord record, bool overlay)
            {
                ResetFindings();

                if(!overlay || _overview.DisplaySize.IsEmpty)
                {
                    return;
                }

                // 舊紀錄的 Detail 末尾記下疊圖來源工具。名稱有歧義時保留手動定位。
                var tools = record.Tools.Where(tool => record.OverlayToolId is { } id ? tool.ToolId == id : record.Detail.EndsWith($" 疊圖：{tool.Name}。", StringComparison.Ordinal)).Take(2).ToArray();

                if(tools.Length != 1)
                {
                    return;
                }
                var  tool = tools[0];
                Size size = _overview.DisplaySize;

                for(int index = 0; index < tool.Findings.Length; index++)
                {
                    var region = tool.Findings[index];

                    if(region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 || region.Width > size.Width - region.X || region.Height > size.Height - region.Y)
                    {
                        continue;
                    }
                    _findings.Items.Add(new FindingChoice($"{tool.Name} · {tool.Status} · 區域 {index + 1}", new Roi(region.X, region.Y, region.Width, region.Height), tool.Status is InspectionStatus.NG or InspectionStatus.ERROR));
                }

                if(_findings.Items.Count == 0)
                {
                    return;
                }
                _findings.Enabled       = true;
                _findings.SelectedIndex = 0;

                if(_findings.SelectedItem is FindingChoice selected)
                {
                    Select(selected.Region, selected.Rejected, selected.Text);
                }
            }

            /// <summary>將全圖點選換算為同一畫面座標的手動放大區。</summary>
            internal void SelectAt(Point client)
            {
                if(!_overview.TryClientToImage(client, out PointF pixel))
                {
                    return;
                }
                Size size   = _overview.DisplaySize;
                int  width  = Math.Max(1, size.Width  / 5);
                int  height = Math.Max(1, size.Height / 5);
                int  x      = Math.Clamp((int)Math.Floor(pixel.X + .5f) - width  / 2, 0, size.Width  - width);
                int  y      = Math.Clamp((int)Math.Floor(pixel.Y + .5f) - height / 2, 0, size.Height - height);
                _findings.SelectedIndex = -1;
                Select(new Roi(x, y, width, height), rejected: false, title: null);
            }

            /// <summary>清除定位，保留畫面來源供使用者點選。</summary>
            private void ResetFindings()
            {
                _findings.Items.Clear();
                _findings.Enabled = false;
                _overview.SetFocusMarker(null, rejected: false);
                _detail.SetFocusRegion(null);
                _hint.Text                  = _overview.DisplaySize.IsEmpty ? "等待影像" : "點選左圖放大";
                _hint.AccessibleDescription = _hint.Text;
            }

            /// <summary>在全圖標記選區，並在右側顯示對應局部。</summary>
            private void Select(Roi region, bool rejected, string? title)
            {
                _overview.SetFocusMarker(region, rejected);
                _detail.SetFocusRegion(region);
                _hint.Text                  = $"{(title is null ? "手動放大　" : "")}({region.X}, {region.Y}) {region.Width} × {region.Height} px";
                _hint.AccessibleDescription = title is null ? _hint.Text : $"{title}　{_hint.Text}";
            }

            /// <summary>供操作者選取的結果區域及顯示名稱。</summary>
            private sealed record FindingChoice(string Text, Roi Region, bool Rejected)
            {
                /// <summary>提供結果區域下拉選單使用的文字。</summary>
                public override string ToString() => Text;
            }
        }
    }
}
