using System.Diagnostics;
using System.Text;

namespace WorkSystemLauncher;

static class EdgeExtensionSetup
{
    // Invoke only the visible load button on a verified Edge extensions page.
    const string OpenFolderPicker = """
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Web.Extensions
        Add-Type -TypeDefinition @'
        using System;
        using System.Runtime.InteropServices;
        using System.Text;
        public static class WorkSystemEdgeWindow {
          [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
          [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window,uint flags);
          [DllImport("user32.dll", SetLastError=true)]
          static extern uint SendInput(uint count, Input[] inputs, int size);
          [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputData Data; }
          [StructLayout(LayoutKind.Explicit)] struct InputData {
            [FieldOffset(0)] public Key Key;
            [FieldOffset(0)] public Mouse Mouse;
          }
          [StructLayout(LayoutKind.Sequential)] struct Key {
            public ushort VirtualKey, ScanCode; public uint Flags, Time; public IntPtr Extra;
          }
          [StructLayout(LayoutKind.Sequential)] struct Mouse {
            public int X, Y; public uint Data, Flags, Time; public IntPtr Extra;
          }
          static Input KeyEvent(ushort key, ushort scan, uint flags) {
            return new Input { Type=1, Data=new InputData { Key=new Key { VirtualKey=key, ScanCode=scan, Flags=flags } } };
          }
          public static bool Navigate(IntPtr window) { return FocusAddress(window) && EnterAddress(window,"edge://extensions/"); }
          public static bool FocusAddress(IntPtr window, bool dialog=false) {
            if (GetForegroundWindow()!=window) return false;
            ushort modifier=(ushort)(dialog?0x12:0x11), key=(ushort)(dialog?0x44:0x4C);
            var focus=new[]{KeyEvent(modifier,0,0),KeyEvent(key,0,0),KeyEvent(key,0,2),KeyEvent(modifier,0,2)};
            if (SendInput((uint)focus.Length,focus,Marshal.SizeOf(typeof(Input)))!=focus.Length) return false;
            System.Threading.Thread.Sleep(200);
            return GetForegroundWindow()==window;
          }
          public static bool EnterAddress(IntPtr window,string address,bool enter=true) {
            if (GetForegroundWindow()!=window || String.IsNullOrWhiteSpace(address)) return false;
            var input=new Input[address.Length*2+(enter?2:0)];
            int i=0;
            foreach(char ch in address) {
              input[i++]=KeyEvent(0,ch,4);
              input[i++]=KeyEvent(0,ch,6);
            }
            if(enter){input[i++]=KeyEvent(0x0D,0,0);input[i]=KeyEvent(0x0D,0,2);}
            return SendInput((uint)input.Length,input,Marshal.SizeOf(typeof(Input)))==input.Length;
          }
          [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
          [StructLayout(LayoutKind.Sequential)] struct GuiThread {
            public int Size,Flags;
            public IntPtr Active,Focus,Capture,MenuOwner,MoveSize,Caret;
            public Rect CaretRectangle;
          }
          [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
          [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref GuiThread info);
          [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Rect bounds);
          [DllImport("user32.dll")] static extern bool IsChild(IntPtr parent,IntPtr child);
          [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder text,int size);
          [DllImport("user32.dll",CharSet=CharSet.Unicode)]
          static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr length,StringBuilder text,uint flags,uint timeout,out IntPtr result);

          [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr dialog,int id);
          [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
          [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
          [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
          public static bool ClickFolderDefault(IntPtr dialog) {
            if(GetForegroundWindow()!=dialog)return false;
            var button=GetDlgItem(dialog,1);
            if(button==IntPtr.Zero||!IsChild(dialog,button)||!IsWindowEnabled(button)||!IsWindowVisible(button))return false;
            var name=new StringBuilder(100);
            if(GetClassName(button,name,name.Capacity)==0||!name.ToString().Equals("Button",StringComparison.OrdinalIgnoreCase))return false;
            var title=new StringBuilder(120);
            IntPtr result;
            if(SendMessageTimeout(button,13,(IntPtr)title.Capacity,title,2,500,out result)==IntPtr.Zero)return false;
            var label=title.ToString().Trim();
            int suffix=label.Length-4;
            if(suffix>=0&&label[suffix]=='('&&label[suffix+1]=='&'&&label[suffix+3]==')')
              label=label.Substring(0,suffix).TrimEnd();
            label=label.Replace("&","");
            if(label!="폴더 선택"&&!label.Equals("Select Folder",StringComparison.OrdinalIgnoreCase))return false;
            return PostMessage(button,0x00F5,IntPtr.Zero,IntPtr.Zero);
          }
          public static string ReadPickerAddress(IntPtr dialog) {
            if(GetForegroundWindow()!=dialog)return null;
            uint pid;
            uint thread=GetWindowThreadProcessId(dialog,out pid);
            var info=new GuiThread{Size=Marshal.SizeOf(typeof(GuiThread))};
            if(thread==0||!GetGUIThreadInfo(thread,ref info)||!IsChild(dialog,info.Focus))return null;
            var name=new StringBuilder(100);
            if(GetClassName(info.Focus,name,name.Capacity)==0||!name.ToString().Equals("Edit",StringComparison.OrdinalIgnoreCase))return null;
            Rect window,edit;
            if(!GetWindowRect(dialog,out window)||!GetWindowRect(info.Focus,out edit))return null;
            // The folder-name edit is below the file list. Only the upper address edit is eligible.
            if(edit.Top<window.Top||edit.Bottom>window.Top+(window.Bottom-window.Top)/3)return null;
            var value=new StringBuilder(4096);
            IntPtr result;
            return SendMessageTimeout(info.Focus,13,(IntPtr)value.Capacity,value,2,500,out result)==IntPtr.Zero?null:value.ToString();
          }
          public static bool Press(IntPtr window,ushort key) {
            if(GetForegroundWindow()!=window)return false;
            return SendInput(2,new[]{KeyEvent(key,0,0),KeyEvent(key,0,2)},Marshal.SizeOf(typeof(Input)))==2;
          }
        }
        '@
        function IsAddress($field) {
          if(!$field -or $field.Current.ControlType -ne [System.Windows.Automation.ControlType]::Edit){return $false}
          $names=@('Address and search bar','Address bar','Search or enter web address',
            '주소 표시줄 및 검색 창','주소 및 검색 창','주소 및 검색 표시줄','주소 표시줄','웹 주소 검색 또는 입력')
          return $field.Current.AutomationId -in @('addressEditBox','omnibox','view_1017') -or
            $field.Current.Name.Trim() -in $names -or $field.Current.HelpText.Trim() -in $names
        }
        function SameFolder($first,$second){
          return ([string]$first).TrimEnd([char]92) -ieq ([string]$second).TrimEnd([char]92)
        }
        function ReadFolderAddress($handle) {
          for($i=0;$i -lt 8;$i++){
            if([WorkSystemEdgeWindow]::GetForegroundWindow() -ne $handle){return $null}
            $native=[WorkSystemEdgeWindow]::ReadPickerAddress($handle)
            if($null -ne $native){return $native}
            $focus=$automation::FocusedElement
            $root=$automation::FromHandle($handle)
            $rect=$focus.Current.BoundingRectangle
            $bounds=$root.Current.BoundingRectangle
            if($focus.Current.ControlType -eq [System.Windows.Automation.ControlType]::Edit -and
               $rect.Top -ge $bounds.Top -and $rect.Bottom -le ($bounds.Top+$bounds.Height/3)){
              $value=$null
              if($focus.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern,[ref]$value)){return $value.Current.Value}
            }
            Start-Sleep -Milliseconds 100
          }
          return $null
        }
        function OpenCurrentExtensionFolder($owner,$processId) {
          $target=$env:WORKSYSTEM_EXTENSION_FOLDER
          if(!$target -or -not (Test-Path -LiteralPath (Join-Path $target 'manifest.json') -PathType Leaf)){return $false}
          $wait=[Diagnostics.Stopwatch]::StartNew()
          while($wait.Elapsed.TotalSeconds -lt 8){
            $handle=[WorkSystemEdgeWindow]::GetForegroundWindow()
            if($handle -ne [IntPtr]::Zero -and $handle -ne $owner){
              try{
                $dialog=$automation::FromHandle($handle)
                if($dialog.Current.ClassName -eq '#32770' -and
                   $dialog.Current.Name -match '^(Select the extension directory|확장\s*디렉토리|확장\s*디렉터리)' -and
                   ($dialog.Current.ProcessId -eq $processId -or [WorkSystemEdgeWindow]::GetAncestor($handle,3) -eq [WorkSystemEdgeWindow]::GetAncestor($owner,3))){
                  if(![WorkSystemEdgeWindow]::FocusAddress($handle,$true)){return $false}
                  $address=(ReadFolderAddress $handle)
                  if($null -eq $address -or ![WorkSystemEdgeWindow]::EnterAddress($handle,$target,$false)){return $false}
                  $written=$null
                  for($attempt=0;$attempt -lt 12;$attempt++){
                    Start-Sleep -Milliseconds 150
                    $written=ReadFolderAddress $handle
                    if(SameFolder $written $target){break}
                  }
                  if(!(SameFolder $written $target) -or ![WorkSystemEdgeWindow]::Press($handle,13)){return $false}
                  for($i=0;$i -lt 8;$i++){
                    Start-Sleep -Milliseconds 250
                    if([WorkSystemEdgeWindow]::GetForegroundWindow() -ne $handle){return $false}
                    if(![WorkSystemEdgeWindow]::FocusAddress($handle,$true)){return $false}
                    $current=(ReadFolderAddress $handle)
                    if($null -eq $current){return $false}
                    $arrived=SameFolder $current $target
                    [void][WorkSystemEdgeWindow]::Press($handle,27)
                    if($arrived){return $true}
                  }
                  return $false
                }
              }catch [System.Windows.Automation.ElementNotAvailableException]{}
            }
            Start-Sleep -Milliseconds 200
          }
          return $false
        }

        function EdgeAddress($handle){
          $window=$automation::FromHandle($handle)
          foreach($field in $window.FindAll($scope,$edits)){
            if($field.Current.IsOffscreen -or -not (IsAddress $field)){continue}
            $value=$null
            if($field.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern,[ref]$value)){return $value.Current.Value}
          }
          return ''
        }
        function MoveEdge($handle,$address){
          $target=($address -replace '^edge://','').TrimEnd('/')
          if(((EdgeAddress $handle) -replace '^edge://','').TrimEnd('/') -eq $target){return $true}
          if(![WorkSystemEdgeWindow]::FocusAddress($handle) -or ![WorkSystemEdgeWindow]::EnterAddress($handle,$address)){return $false}
          for($i=0;$i -lt 15;$i++){
            Start-Sleep -Milliseconds 160
            if([WorkSystemEdgeWindow]::GetForegroundWindow() -ne $handle){return $false}
            if(((EdgeAddress $handle) -replace '^edge://','').TrimEnd('/') -eq $target.TrimEnd('/')){return $true}
          }
          return $false
        }
        function ReadEdgeJson($file){
          if(!(Test-Path -LiteralPath $file -PathType Leaf)){return $null}
          try {
            $serializer=New-Object System.Web.Script.Serialization.JavaScriptSerializer
            $serializer.MaxJsonLength=[int]::MaxValue
            return $serializer.DeserializeObject([IO.File]::ReadAllText($file))
          }catch{return $null}
        }
        function RegisteredExtensions(){
          $profile=Join-Path (Join-Path $env:LOCALAPPDATA 'Microsoft\Edge\User Data') $env:WORKSYSTEM_EDGE_PROFILE
          $seen=New-Object 'System.Collections.Generic.HashSet[string]'
          foreach($file in @('Secure Preferences','Preferences')){
            $data=ReadEdgeJson (Join-Path $profile $file)
            if(!$data -or !$data['extensions'] -or !$data['extensions']['settings']){continue}
            foreach($item in $data['extensions']['settings'].GetEnumerator()){
              $id=$item.Key;$entry=$item.Value
              if($id -notmatch '^[a-p]{32}$'){continue}
              $path=[string]$entry['path']
              $info=$entry['manifest']
              if((!$info -or !$info['name'] -or !$info['version']) -and [IO.Path]::IsPathRooted($path)){
                $info=ReadEdgeJson (Join-Path $path 'manifest.json')
              }
              if(!$info -or $info['name'] -cne 'WorkSystemLauncher 자동 로그인'){continue}
              if($seen.Add($id)){[pscustomobject]@{Id=$id;Path=$path;Version=[string]$info['version']}}
            }
          }
        }
        function TryInvoke($control){
          $pattern=$null
          if(!$control -or !$control.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)){return $false}
          $pattern.Invoke()
          return $true
        }

        function FindAction($nodes,$label,$automationId=''){
          $walker=[System.Windows.Automation.TreeWalker]::RawViewWalker
          $found=@{}
          foreach($item in $nodes){
            $info=$item.Current
            if($info.IsOffscreen -or !$info.IsEnabled -or
               (([string]$info.Name).Trim() -notmatch $label -and (!$automationId -or $info.AutomationId -ne $automationId))){continue}
            $control=$item
            for($depth=0;$control -and $depth -lt 4;$depth++){
              $pattern=$null
              if(!$control.Current.IsOffscreen -and $control.Current.IsEnabled -and
                 $control.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)){
                $found[($control.GetRuntimeId() -join ':')]=$control
                break
              }
              $control=$walker.GetParent($control)
            }
          }
          return @($found.Values)
        }
        function LoadCommand($handle){
          $window=$automation::FromHandle($handle)
          return @(FindAction ($window.FindAll($scope,$all)) '^(Load unpacked|압축\s*(?:(?:을\s*)?푼|풀린)\s*(?:확장\s*(?:프로그램)?|파일)\s*(?:로드|불러오기|로드하기))$' 'loadUnpacked')
        }
        function SyncExtensions($handle,$processId){
          $target=[IO.Path]::GetFullPath($env:WORKSYSTEM_EXTENSION_FOLDER)
          if(!(Test-Path -LiteralPath (Join-Path $target 'manifest.json') -PathType Leaf)){return 4}
          if(@(RegisteredExtensions|Where-Object {SameFolder $_.Path $target}).Count -eq 1){return 0}
          if(@(LoadCommand $handle).Count -ne 1){return 2}
          if(!(MoveEdge $handle 'edge://extensions/')){return 3}
          $load=@(LoadCommand $handle)
          if($load.Count -ne 1 -or !(TryInvoke $load[0])){return 2}
          $atTarget=OpenCurrentExtensionFolder $handle $processId
          $front=[WorkSystemEdgeWindow]::GetForegroundWindow()
          $dialog=$automation::FromHandle($front)
          if($dialog.Current.ClassName -ne '#32770' -or $dialog.Current.Name -notmatch '^(Select the extension directory|확장\s*디렉토리|확장\s*디렉터리)'){return 4}
          if(!$atTarget){
            if($dialog.Current.ProcessId -ne $processId -and [WorkSystemEdgeWindow]::GetAncestor($front,3) -ne [WorkSystemEdgeWindow]::GetAncestor($handle,3)){return 4}
            $fields=@($dialog.FindAll($scope,$edits)|Where-Object {
              !$_.Current.IsOffscreen -and $_.Current.IsEnabled -and
                ($_.Current.AutomationId -eq '1152' -or ([string]$_.Current.Name).Trim() -match '^(Folder|폴더)\s*:?$')
            })
            if($fields.Count -ne 1){return 7}
            $field=$null
            if(!$fields[0].TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern,[ref]$field) -or $field.Current.IsReadOnly){return 7}
            $field.SetValue($target)
            if(!(SameFolder $field.Current.Value $target)){return 7}
          }
          $select=@(FindAction ($dialog.FindAll($scope,$all)) '^(Select Folder|폴더 선택)$')
          if(!($select.Count -eq 1 -and (TryInvoke $select[0])) -and ![WorkSystemEdgeWindow]::ClickFolderDefault($front)){return 8}
          for($check=0;$check -lt 40;$check++){
            $installed=@(RegisteredExtensions|Where-Object {SameFolder $_.Path $target})
            if($installed.Count -eq 1){return 0}
            Start-Sleep -Milliseconds 250
          }
          return 5
        }
        $automation=[System.Windows.Automation.AutomationElement]
        $scope=[System.Windows.Automation.TreeScope]::Descendants
        $all=[System.Windows.Automation.Condition]::TrueCondition
        $edits=[System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty,[System.Windows.Automation.ControlType]::Edit)
        $buttons=[System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button)
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $navigationAttempts=0
        $navigationSubmitted=$false
        $pageReached=$false
        $edgeForeground=$false
        while($watch.Elapsed.TotalSeconds -lt 18){
          try{
              $handle=[WorkSystemEdgeWindow]::GetForegroundWindow()
              if($handle -eq [IntPtr]::Zero){Start-Sleep -Milliseconds 250;continue}
              $window=$automation::FromHandle($handle)
              if(!$window -or !$window.Current.ProcessId){Start-Sleep -Milliseconds 250;continue}
              $process=Get-Process -Id $window.Current.ProcessId -ErrorAction SilentlyContinue
              if(!$process -or $process.ProcessName -ne 'msedge'){Start-Sleep -Milliseconds 250;continue}
              $edgeForeground=$true
              $isExtensionPage=$false
              foreach($field in $window.FindAll($scope,$edits)){
                if($field.Current.IsOffscreen -or -not (IsAddress $field)){continue}
                $value=$null
                if($field.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern,[ref]$value) -and
                    $value.Current.Value.Trim() -match '^(edge://extensions|extensions)/?$'){
                  $isExtensionPage=$true
                  break
                }
              }
              if(-not $isExtensionPage){
                if(!$navigationSubmitted -and $navigationAttempts -lt 3 -and $watch.Elapsed.TotalMilliseconds -ge 1200 -and
                    $window.Current.ClassName -eq 'Chrome_WidgetWin_1'){
                  $navigationAttempts++
                  $navigationSubmitted=[WorkSystemEdgeWindow]::Navigate($handle)
                }
                Start-Sleep -Milliseconds 250
                continue
              }
              $pageReached=$true
              exit (SyncExtensions $handle $process.Id)
          }catch [System.Windows.Automation.ElementNotAvailableException]{}
          Start-Sleep -Milliseconds 300
        }
        if($pageReached){exit 2}
        [Console]::Error.WriteLine("Edge foreground="+$edgeForeground+"; navigation submitted="+$navigationSubmitted)
        exit 3
        """;

    public static string ReadCurrentProfile()
    {
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","Edge","User Data");
        try
        {
            using var data=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"Local State")));
            string? profile=data.RootElement.GetProperty("profile").GetProperty("last_used").GetString();
            if(profile!=null && System.Text.RegularExpressions.Regex.IsMatch(profile,@"^(Default|Profile [0-9]+)$") &&
                Directory.Exists(Path.Combine(root,profile)))return profile;
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
        catch(System.Text.Json.JsonException){}
        catch(KeyNotFoundException){}
        return "Default";
    }

    public static bool HasRegisteredFolder(string extensionFolder,string profile)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(profile,@"^(Default|Profile [0-9]+)$"))return false;
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","Edge","User Data",profile);
        var expected=Path.TrimEndingDirectorySeparator(Path.GetFullPath(extensionFolder));
        foreach(var name in new[]{"Secure Preferences","Preferences"})
        {
            try
            {
                using var document=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root,name)));
                if(!document.RootElement.TryGetProperty("extensions",out var extensions)||extensions.ValueKind!=System.Text.Json.JsonValueKind.Object||
                   !extensions.TryGetProperty("settings",out var settings)||settings.ValueKind!=System.Text.Json.JsonValueKind.Object)continue;
                foreach(var entry in settings.EnumerateObject().Where(e=>e.Value.ValueKind==System.Text.Json.JsonValueKind.Object))
                {
                    if(!entry.Value.TryGetProperty("location",out var location)||location.ValueKind!=System.Text.Json.JsonValueKind.Number||
                       !location.TryGetInt32(out int kind)||kind!=4||!entry.Value.TryGetProperty("path",out var path)||
                       path.ValueKind!=System.Text.Json.JsonValueKind.String)continue;
                    var registered=path.GetString();
                    if(registered!=null&&Path.IsPathFullyQualified(registered)&&
                       StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registered)),expected))return true;
                }
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            catch(System.Text.Json.JsonException){}
            catch(ArgumentException){}
        }
        return false;
    }

    public static async Task<int> TryOpenPickerAsync(string extensionFolder,string profile)
    {
        string powershell=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        string scriptPath=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        try
        {
            File.WriteAllText(scriptPath,OpenFolderPicker,new UTF8Encoding(false));
            var start=new ProcessStartInfo(powershell){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true
            };
            start.Environment["WORKSYSTEM_EXTENSION_FOLDER"]=extensionFolder;
            start.Environment["WORKSYSTEM_EDGE_PROFILE"]=profile;
            start.Environment["WORKSYSTEM_SETUP_SCRIPT"]=scriptPath;
            const string readScript="& ([ScriptBlock]::Create([IO.File]::ReadAllText($env:WORKSYSTEM_SETUP_SCRIPT,[Text.Encoding]::UTF8)))";
            foreach(var arg in new[]{"-NoLogo","-STA","-NoProfile","-NonInteractive","-Command",readScript})
                start.ArgumentList.Add(arg);
            using var worker=Process.Start(start);
            if(worker==null)return 3;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(95));
            try
            {
                var errors=worker.StandardError.ReadToEndAsync(timeout.Token);
                await worker.WaitForExitAsync(timeout.Token);
                await errors;
                return worker.ExitCode;
            }
            catch(OperationCanceledException){if(!worker.HasExited)worker.Kill();return 3;}
        }
        finally
        {
            File.Delete(scriptPath);
        }
    }
}
