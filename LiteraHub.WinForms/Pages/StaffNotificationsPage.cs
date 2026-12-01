using FontAwesome.Sharp;
using LiteraHub.Data.Repositories;
using LiteraHub.WinForms.Controls;
using LiteraHub.WinForms.Forms;
using LiteraHub.WinForms.Theming;

namespace LiteraHub.WinForms.Pages;

internal sealed class StaffNotificationsPage : ThemedUserControl
{
    private readonly StaffNotificationRepository _repo;
    private readonly Func<string,Task> _open;
    private readonly Action _changed;
    private readonly TableLayoutPanel _list=new(){Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(16)};
    private readonly DetailsPageHeader _header=new(){HeadingText="Notifications",AlignBackToRightEdge=true,SubtitleText="Your library alerts and notification history."};
    private readonly ModuleSummaryCardStrip _summary=new();
    private readonly ThemedSearchBox _search=new(){Dock=DockStyle.Fill,Placeholder="Search alert or reference...",Margin=new Padding(0,4,8,4)};
    private readonly ThemedStudentsFilterSort _filter=new(false,true);
    private readonly CatalogSortButton _sort=new();
    private readonly CatalogFilterChips _chips=new();
    private readonly CatalogEmptyState _empty=new();
    private readonly ThemedDataGridView _grid=new(){Dock=DockStyle.Fill,ReadOnlyDisplayMode=true};
    private readonly ThemedFilterDropdown _size=new(new[]{"10","25","50","100"}){Size=new Size(68,32)};
    private readonly CenteredIconButton _all=new(){Text="Mark All Read",TextOnly=true,Size=new Size(160,48),Dock=DockStyle.Fill,Margin=new Padding(0,4,0,4)};
    private readonly CenteredIconButton _prev=new(){Text="‹",TextOnly=true,Size=new Size(36,32)},_next=new(){Text="›",TextOnly=true,Size=new Size(36,32)};
    private readonly Label _status=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},_count=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},_pageLabel=new(){Size=new Size(64,32),TextAlign=ContentAlignment.MiddleCenter},_rowsLabel=new(){Text="Rows:",Size=new Size(42,32),TextAlign=ContentAlignment.MiddleCenter};
    private readonly System.Windows.Forms.Timer _delay=new(){Interval=250};
    private readonly System.Windows.Forms.Timer _poll=new(){Interval=15000};
    private readonly ToolTip _tips=new(){ShowAlways=true};
    private StaffNoticePage? _result;
    private int _page=1,_sortIndex;
    private bool _busy,_pending,_loaded,_failed;
    public bool IsBusy=>_busy;
    private int PageSize=>new[]{10,25,50,100}[Math.Clamp(_size.SelectedIndex,0,3)];
    private int PageCount=>Math.Max(1,((_result?.Total??0)+PageSize-1)/PageSize);
    public StaffNotificationsPage(StaffNotificationRepository repo,Func<string,Task> open,Action changed)
    {
        _repo=repo;_open=open;_changed=changed;
        foreach(var b in _header.Controls.OfType<DetailsPageHeader.DetailsBackButton>())b.Visible=false;
        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(int h in new[]{98,ModuleSummaryCardStrip.PreferredRowHeight,56,36,0,60})_list.RowStyles.Add(h==0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
        _list.Controls.Add(_header,0,0);
        _summary.Add("Unread",IconChar.Bell,()=>_filter.SetStatusIndex(1));_summary.Add("Read",IconChar.CheckCircle,()=>_filter.SetStatusIndex(2));_summary.Add("Active Alerts",IconChar.ExclamationCircle);
        // Active Alerts is informational, not a read-state filter.
        _list.Controls.Add(_summary,0,1);
        var toolbar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=Padding.Empty};_list.Controls.Add(toolbar,0,2);_list.Controls.Add(_status,0,3);
        CatalogToolbarChrome.Install(_list,toolbar,_status,_search,_filter,_all,_sort,_chips,false,true);toolbar.ColumnStyles[3].Width=160;
        var results=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};results.Controls.Add(_grid);results.Controls.Add(_empty);_empty.Visible=false;_list.Controls.Add(results,0,4);
        var paging=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,Padding=new Padding(0,12,0,0)};
        paging.RowStyles.Add(new RowStyle(SizeType.Percent,100));paging.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));paging.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,300));
        var right=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Margin=Padding.Empty};right.Controls.AddRange(new Control[]{_next,_pageLabel,_prev,_size,_rowsLabel});foreach(Control c in right.Controls)c.Margin=new Padding(4,8,0,0);
        paging.Controls.Add(_count,0,0);paging.Controls.Add(right,1,0);_list.Controls.Add(paging,0,5);Controls.Add(_list);
        foreach(var (name,min,weight) in new[]{("Alert",180,230),("Reference",100,100),("Received",155,170),("State",110,110),("Status",90,90),("Actions",55,55)})
        {
            var c=new DataGridViewTextBoxColumn{Name=name,HeaderText=name=="Actions"?"":name,MinimumWidth=min,FillWeight=weight,SortMode=DataGridViewColumnSortMode.NotSortable};
            if(name is "Status" or "Actions"){c.AutoSizeMode=DataGridViewAutoSizeColumnMode.None;c.Width=min;c.HeaderCell.Style.Padding=c.DefaultCellStyle.Padding=Padding.Empty;c.HeaderCell.Style.Alignment=c.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;}else c.AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
            _grid.Columns.Add(c);
        }
        _filter.ConfigureStatuses(new[]{"All","Unread","Read"});_sort.Configure(new[]{"Newest First","Oldest First"},()=>_sortIndex,i=>{_sortIndex=i;Changed();});
        _search.TextChanged+=(_,_)=>Changed();_filter.SelectionChanged+=(_,_)=>Changed();_size.SelectedIndexChanged+=(_,_)=>Changed();
        _prev.Click+=async(_,_)=>{if(_page>1){_page--;await ReloadAsync();}};_next.Click+=async(_,_)=>{if(_page<PageCount){_page++;await ReloadAsync();}};
        _all.Click+=async(_,_)=>await MarkAllAsync();_delay.Tick+=async(_,_)=>{_delay.Stop();await ReloadAsync();};_poll.Tick+=async(_,_)=>{if(!_busy&&FindForm()?.WindowState!=FormWindowState.Minimized)await ReloadAsync();};
        _empty.ActionRequested+=async(_,_)=>{if(_failed)await ReloadAsync();else if(_search.Text.Length>0)_search.Text="";else _filter.ClearFilters();};
        _grid.CellPainting+=PaintCell;_grid.ShowCellToolTips=true;
        _grid.CellToolTipTextNeeded+=(_,e)=>{if(e.RowIndex>=0&&e.ColumnIndex>=0&&_grid.Rows[e.RowIndex].Tag is StaffNoticeRow row)e.ToolTipText=_grid.Columns[e.ColumnIndex].Name switch{"Status"=>row.ReadAt.HasValue?"Read":"Unread","Actions"=>"View Matching Records",_=>Convert.ToString(_grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value)??""};};
        _grid.CellMouseMove+=(_,e)=>_grid.Cursor=e.RowIndex>=0&&e.ColumnIndex>=0&&_grid.Columns[e.ColumnIndex].Name=="Actions"?Cursors.Hand:Cursors.Default;
        _grid.MouseLeave+=(_,_)=>_grid.Cursor=Cursors.Default;
        _grid.CellMouseUp+=async(_,e)=>{if(e.Button==MouseButtons.Left&&e.RowIndex>=0&&e.ColumnIndex>=0&&_grid.Columns[e.ColumnIndex].Name=="Actions"&&_grid.Rows[e.RowIndex].Tag is StaffNoticeRow row)await OpenAsync(row);};
        ApplyTheme();
    }
    protected override async void OnLoad(EventArgs e){base.OnLoad(e);if(!_loaded){_loaded=true;await ReloadAsync();if(!IsDisposed)_poll.Start();}}
    private void Changed(){if(!_loaded||IsDisposed)return;_page=1;_pending=true;_delay.Stop();_delay.Start();}
    private async Task ReloadAsync()
    {
        if(IsDisposed||Disposing)return;if(_busy){_pending=true;return;}_busy=true;_pending=false;_failed=false;_all.Enabled=_prev.Enabled=_next.Enabled=false;
        try
        {
            var result=await _repo.GetPageAsync(_search.Text,_filter.StatusOptions[_filter.StatusIndex],_sortIndex==1,_page,PageSize);
            if(IsDisposed||Disposing||_pending)return;_result=result;_page=result.Page;
            _summary.SetValues(result.Unread,result.Read,result.Active);
            if(IsDisposed||Disposing||_pending)return;
            _grid.Rows.Clear();foreach(var row in result.Rows){int i=_grid.Rows.Add(StaffNotificationRepository.Label(row.Kind),"#"+row.EntityId,DateTime.SpecifyKind(row.CreatedAt,DateTimeKind.Utc).ToLocalTime().ToString("MMM dd, yyyy HH:mm"),row.ResolvedAt.HasValue?"Resolved":"Active",row.ReadAt.HasValue?"Read":"Unread","›");_grid.Rows[i].Tag=row;}
            _grid.ClearRowSelection();_status.Text=result.Total==0?"No matching records.":$"{result.Total:N0} matching notifications.";
            int start=(_page-1)*PageSize;_count.Text=$"Showing {(result.Total==0?0:start+1)}–{Math.Min(start+PageSize,result.Total)} of {result.Total}";_pageLabel.Text=$"{_page} / {PageCount}";
            var chips=new List<(string,Action)>();if(_filter.StatusIndex>0)chips.Add(("Status: "+_filter.StatusOptions[_filter.StatusIndex],_filter.ClearStatus));CatalogToolbarChrome.ShowChips(_list,_chips,chips,_filter.ClearFilters);
            _empty.Visible=result.Total==0;if(_empty.Visible){_empty.Configure(_search.Text.Length>0?CatalogEmptyKind.NoSearchResults:CatalogEmptyKind.NoFilterResults,false,"notification","notifications","alert or reference");_empty.BringToFront();}
            _all.Enabled=result.Unread>0;_prev.Enabled=_page>1;_next.Enabled=_page<PageCount;
        }
        catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);if(!IsDisposed){_result=null;_failed=true;_grid.Rows.Clear();_summary.SetUnavailable();_status.Text="Unable to load notifications.";_count.Text="Showing —";_pageLabel.Text="—";_empty.Configure(CatalogEmptyKind.LoadFailed,false,"notification","notifications");_empty.Visible=true;_empty.BringToFront();}}
        finally{_busy=false;if(!IsDisposed&&_pending){_delay.Stop();_delay.Start();}}
    }
    private async Task MarkAllAsync(){if(_busy||_result is null)return;_busy=true;try{await _repo.MarkReadAsync(_result.ThroughId);_changed();}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);if(!IsDisposed)ThemedMessageDialog.ShowAlert(FindForm(),"Notifications","Unable to mark notifications as read.");}finally{_busy=false;if(!IsDisposed)await ReloadAsync();}}
    private async Task OpenAsync(StaffNoticeRow row){if(_busy)return;_busy=true;try{await _repo.MarkReadAsync(row.NotificationId,row.Kind,row.NotificationId);_changed();}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);if(!IsDisposed)_status.Text="Unable to open notification.";return;}finally{_busy=false;}if(!IsDisposed)await _open(row.Kind);}
    private void PaintCell(object? sender,DataGridViewCellPaintingEventArgs e)
    {
        if(e.RowIndex<0||e.ColumnIndex<0||e.Graphics is not { } g)return;var name=_grid.Columns[e.ColumnIndex].Name;if(name is not ("Status" or "Actions"))return;e.PaintBackground(e.CellBounds,false);int x=e.CellBounds.Left+e.CellBounds.Width/2,y=e.CellBounds.Top+e.CellBounds.Height/2;
        bool read=Convert.ToString(e.Value)=="Read";using var pen=new Pen(name=="Actions"?Theme.Colors.Accent:read?Theme.Colors.PillGoodText:Theme.Colors.Accent,2){StartCap=System.Drawing.Drawing2D.LineCap.Round,EndCap=System.Drawing.Drawing2D.LineCap.Round};var old=g.SmoothingMode;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if(name=="Actions")g.DrawLines(pen,new[]{new Point(x-4,y-7),new Point(x+3,y),new Point(x-4,y+7)});else{g.DrawEllipse(pen,x-9,y-9,18,18);if(read)g.DrawLines(pen,new[]{new Point(x-5,y),new Point(x-1,y+4),new Point(x+5,y-4)});else{using var b=new SolidBrush(Theme.Colors.Accent);g.FillEllipse(b,x-3,y-3,6,6);}}g.SmoothingMode=old;e.Handled=true;
    }
    protected override void ApplyTheme(){base.ApplyTheme();if(_list is null)return;_list.BackColor=Theme.Colors.Background;_status.ForeColor=_count.ForeColor=_rowsLabel.ForeColor=Theme.Colors.TextMuted;_pageLabel.ForeColor=Theme.Colors.Text;_status.Font=_rowsLabel.Font=Theme.Caption;_count.Font=_pageLabel.Font=Theme.Body;foreach(var b in new[]{_all,_prev,_next}){b.Font=Theme.BodyStrong;SemanticActionStyle.Apply(b,SemanticAction.Neutral);}_header.ApplyTheme();_size.ApplyTheme();_filter.ApplyTheme();_sort.ApplyTheme();_grid.ApplyTheme();}
    protected override void Dispose(bool disposing){if(disposing){_delay.Stop();_delay.Dispose();_poll.Stop();_poll.Dispose();_tips.Dispose();}base.Dispose(disposing);}
}
