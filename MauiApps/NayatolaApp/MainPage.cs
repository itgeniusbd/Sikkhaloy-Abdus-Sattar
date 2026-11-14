namespace NayatolaApp;
public class MainPage : ContentPage {
 bool permissionFlow; bool panel; bool inspecting; bool observing; long navigationEpoch; CancellationTokenSource inspectionCancellation=new(); IDispatcherTimer? sessionTimer; readonly Grid root; readonly Grid headerRow;
 readonly WebView web=new(); readonly Grid content=new(); readonly Grid tabs=new() { ColumnDefinitions={new ColumnDefinition(),new ColumnDefinition(),new ColumnDefinition(),new ColumnDefinition()}, BackgroundColor=Color.FromArgb("#008940"), Padding=new Thickness(4) }; readonly Label status=new(){ Text="লোড হচ্ছে…", TextColor=Color.FromArgb("#006B32"), HorizontalTextAlignment=TextAlignment.Center }; readonly VerticalStackLayout error=new(){ Spacing=12,Padding=24,VerticalOptions=LayoutOptions.Center,IsVisible=false }; readonly VerticalStackLayout contact=new(){Spacing=14,Padding=22,IsVisible=false};
 public MainPage(){
 BackgroundColor=Colors.White;
 root=new Grid {RowDefinitions={new RowDefinition(GridLength.Auto),new RowDefinition(GridLength.Star),new RowDefinition(GridLength.Auto)}};
 var header=new Label {Text="নয়াটোলা মাদ্রাসা",FontSize=21,FontAttributes=FontAttributes.Bold,TextColor=Colors.White,BackgroundColor=Color.FromArgb("#008940"),Padding=new Thickness(18,12)};
 headerRow=new Grid { ColumnDefinitions={new ColumnDefinition(GridLength.Star),new ColumnDefinition(GridLength.Auto)}, BackgroundColor=Color.FromArgb("#008940") }; headerRow.Add(header); var permissionButton=new Button {Text="অনুমতি",FontSize=12,BackgroundColor=Color.FromArgb("#D91920"),TextColor=Colors.White,Padding=new Thickness(10,4),Margin=new Thickness(0,4,8,4)}; permissionButton.Clicked+=async(_,_)=>await RequestAttendancePermissionsAsync(true);headerRow.Add(permissionButton,1);root.Add(headerRow); Grid.SetRow(content,1);root.Add(content);Grid.SetRow(tabs,2);root.Add(tabs);
 content.Add(web); content.Add(status);status.VerticalOptions=LayoutOptions.Start;
 error.Add(new Label{Text="পেজ লোড হয়নি। ইন্টারনেট সংযোগ দেখে আবার চেষ্টা করুন।",TextColor=Color.FromArgb("#006B32")});var retry=new Button{Text="আবার চেষ্টা করুন",BackgroundColor=Color.FromArgb("#008940"),TextColor=Colors.White};retry.Clicked+=(_,_)=>Load(web.Source is UrlWebViewSource u ? u.Url : InstitutionConfig.HomeUrl);error.Add(retry);content.Add(error);
 contact.Padding=18;contact.Spacing=12;contact.BackgroundColor=Color.FromArgb("#F2F9F4");contact.VerticalOptions=LayoutOptions.Fill;
 contact.Add(new Label{Text="নয়াটোলা আনওয়ারুল উলুম নো'মানিয়া কামিল মাদ্রাসা কমপ্লেক্স",FontSize=20,FontAttributes=FontAttributes.Bold,TextColor=Color.FromArgb("#006B32"),LineBreakMode=LineBreakMode.WordWrap});
 contact.Add(new Label{Text="স্থাপিত ১৯৬৯",FontSize=14,TextColor=Color.FromArgb("#D91920")});
 contact.Add(BranchCard("ঠিকানা","৩৪৯/১ নয়াটোলা, মগবাজার\nহাতিরঝিল, ঢাকা-১২১৭"));
 var phoneHeading=new HorizontalStackLayout{Spacing=8,Margin=new Thickness(0,3,0,0)};phoneHeading.Add(new Image{Source="phone.svg",WidthRequest=18,HeightRequest=18});phoneHeading.Add(new Label{Text="যোগাযোগ",FontSize=15,FontAttributes=FontAttributes.Bold,TextColor=Color.FromArgb("#006B32")});contact.Add(phoneHeading);
 contact.Add(new Label{Text="ফারুক আহমেদ ভূঁইয়া",FontSize=16,FontAttributes=FontAttributes.Bold,TextColor=Color.FromArgb("#2E3A33")});
 var calls=new VerticalStackLayout{Spacing=10};
 foreach(var (text,target) in new[]{("📞 01711370014","tel:01711370014"),("✉ nayatolakamilmadrasa@gmail.com","mailto:nayatolakamilmadrasa@gmail.com"),("🌐 nayatolamadrasa.com",InstitutionConfig.HomeUrl)}) {var call=new Button{Text=text,FontSize=14,FontAttributes=FontAttributes.Bold,Padding=new Thickness(8,10),MinimumHeightRequest=46,CornerRadius=12,BackgroundColor=target.StartsWith("tel:")?Color.FromArgb("#008940"):Colors.White,TextColor=target.StartsWith("tel:")?Colors.White:Color.FromArgb("#006B32"),BorderColor=Color.FromArgb("#008940"),BorderWidth=1.5,LineBreakMode=LineBreakMode.TailTruncation};call.Clicked+=async(_,_)=>{if(target.StartsWith("https:"))Load(target);else await OpenExternal(new Uri(target));};calls.Add(call);}contact.Add(calls);content.Add(contact);
 var names=new[]{"হোম","লগইন","যোগাযোগ","আরও"};var icons=new[]{"home","login","contact","more"};
 for(int i=0;i<4;i++){var n=i;var panel=new VerticalStackLayout{Spacing=3,Padding=6};panel.Add(new Image{Source=icons[i]+".svg",WidthRequest=22,HeightRequest=22});panel.Add(new Label{Text=names[i],FontSize=12,TextColor=Colors.White,HorizontalTextAlignment=TextAlignment.Center});var tap=new TapGestureRecognizer();tap.Tapped+=async(_,_)=>{if(n<2)Load(n==0?InstitutionConfig.HomeUrl:InstitutionConfig.LoginUrl);else if(n==2){contact.IsVisible=true;web.IsVisible=false;status.IsVisible=false;error.IsVisible=false;}else{var choice=await DisplayActionSheetAsync("আরও","বন্ধ",null,"ওয়েবসাইট","লগইন");if(choice=="ওয়েবসাইট")Load(InstitutionConfig.HomeUrl);if(choice=="লগইন")Load(InstitutionConfig.LoginUrl);}};panel.GestureRecognizers.Add(tap);tabs.Add(panel,i);}
 web.Navigating+=async(_,e)=>{if(!InstitutionConfig.IsTrustedUrl(e.Url)){e.Cancel=true;if(Uri.TryCreate(e.Url,UriKind.Absolute,out var u))await OpenExternal(u);return;}status.IsVisible=true;error.IsVisible=false;ObserveLocation(e.Url);};
 web.Navigated+=(_,e)=>{status.IsVisible=false;error.IsVisible=e.Result!=WebNavigationResult.Success;if(error.IsVisible){ResetInspection();SetPortalChrome(false);}else{ObserveLocation(CurrentLocation()??e.Url);_ = UpdateSessionNavigationAsync();InjectNativePush();}};
 Content=root;Load(InstitutionConfig.HomeUrl);sessionTimer=Dispatcher.CreateTimer();sessionTimer.Interval=TimeSpan.FromSeconds(1);sessionTimer.Tick+=async(_,_)=>await UpdateSessionNavigationAsync();sessionTimer.Start();
 }
 static Border BranchCard(string title,string address){
 var body=new Grid{ColumnDefinitions={new ColumnDefinition(new GridLength(28)),new ColumnDefinition(GridLength.Star)},ColumnSpacing=10,Padding=14};
 body.Add(new Image{Source="location.svg",WidthRequest=24,HeightRequest=24,VerticalOptions=LayoutOptions.Start,Margin=new Thickness(0,3,0,0)});
 var text=new VerticalStackLayout{Spacing=8};text.Add(new Label{Text=title,FontSize=18,FontAttributes=FontAttributes.Bold,TextColor=Color.FromArgb("#006B32"),LineBreakMode=LineBreakMode.WordWrap});text.Add(new Label{Text=address,FontSize=14,LineHeight=1.2,TextColor=Color.FromArgb("#2E3A33"),LineBreakMode=LineBreakMode.WordWrap});body.Add(text,1);
 return new Border{Stroke=Color.FromArgb("#A9D8BC"),StrokeThickness=1,BackgroundColor=Colors.White,StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=new CornerRadius(16)},Content=body};
 }
 void Load(string url){ObserveLocation(url);contact.IsVisible=false;web.IsVisible=true;error.IsVisible=false;status.IsVisible=true;web.Source=url;}
 void OpenPendingPushUrl(){if(AppPush.PendingUrl is string pending && InstitutionConfig.IsTrustedUrl(pending)){AppPush.PendingUrl=null;Load(pending);}}
 void InjectNativePush(){if(web.Handler?.PlatformView is Android.Webkit.WebView native && InstitutionConfig.IsHybridUrl(native.Url??CurrentLocation()))NativePushBridge.Inject(native);}
 static async Task OpenExternal(Uri u){try{if(u.Scheme is "https" or "http")await Microsoft.Maui.ApplicationModel.Browser.Default.OpenAsync(u,BrowserLaunchMode.External);else if(u.Scheme is "tel" or "mailto" or "sms" or "whatsapp")await Launcher.Default.OpenAsync(u);}catch{}}
 protected override void OnAppearing(){base.OnAppearing();if(!observing){observing=true;WebLoadEvents.MainFrameError+=OnMainFrameError;WebLoadEvents.LocationChanged+=OnLocationChanged;}if(inspectionCancellation.IsCancellationRequested)inspectionCancellation=new();sessionTimer?.Start();_ = UpdateSessionNavigationAsync();Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1),async()=>await RequestAttendancePermissionsAsync(false));OpenPendingPushUrl();}
 protected override void OnDisappearing(){sessionTimer?.Stop();ResetInspection();if(observing){observing=false;WebLoadEvents.MainFrameError-=OnMainFrameError;WebLoadEvents.LocationChanged-=OnLocationChanged;}base.OnDisappearing();}
 void SetPortalChrome(bool hidden){panel=hidden;headerRow.IsVisible=!hidden;tabs.IsVisible=!hidden;root.RowDefinitions[0].Height=hidden?new GridLength(0):GridLength.Auto;root.RowDefinitions[2].Height=hidden?new GridLength(0):GridLength.Auto;}
 string? CurrentLocation()=>web.Handler?.PlatformView is Android.Webkit.WebView native?native.Url:(web.Source as UrlWebViewSource)?.Url;
 void ResetInspection(){navigationEpoch++;inspectionCancellation.Cancel();inspectionCancellation.Dispose();inspectionCancellation=new();}
 void ObserveLocation(string? url){ResetInspection();SetPortalChrome(ShellChromePolicy.Hide(url));}
 void OnLocationChanged(string? url){Dispatcher.Dispatch(()=>{if(!observing||!InstitutionConfig.IsTrustedUrl(url))return;ObserveLocation(url);_ = UpdateSessionNavigationAsync();});}
 void OnMainFrameError(string kind,string? url){Dispatcher.Dispatch(()=>{ResetInspection();status.IsVisible=false;error.IsVisible=true;SetPortalChrome(false);});}
 async Task UpdateSessionNavigationAsync(){
 if(inspecting||!observing||contact.IsVisible||error.IsVisible)return;var before=CurrentLocation();if(!ShellChromePolicy.IsPortal(before)){SetPortalChrome(false);return;}if(ShellChromePolicy.PublicRoute(before)){SetPortalChrome(false);return;}inspecting=true;var epoch=navigationEpoch;var token=inspectionCancellation.Token;
 try{var value=await web.EvaluateJavaScriptAsync(ShellChromePolicy.SnapshotScript).WaitAsync(token);if(token.IsCancellationRequested||epoch!=navigationEpoch||!observing||ShellChromePolicy.Context(before)!=ShellChromePolicy.Context(CurrentLocation()))return;SetPortalChrome(ShellChromePolicy.Hide(CurrentLocation(),value?.Trim().Trim('"')));}catch(OperationCanceledException){}catch{if(epoch==navigationEpoch&&observing)SetPortalChrome(ShellChromePolicy.Hide(CurrentLocation()));}finally{inspecting=false;}
 }
 async Task RequestAttendancePermissionsAsync(bool manual){
 if(permissionFlow || (!manual && Preferences.Default.Get("attendance_permission_intro_shown",false)))return;
 permissionFlow=true;
 try{
 Preferences.Default.Set("attendance_permission_intro_shown",true);
 bool accepted=await DisplayAlertAsync("হাজিরার অনুমতি","হাজিরার ছবি/ভিডিওর জন্য ক্যামেরা, অডিওর জন্য মাইক্রোফোন এবং প্রতিষ্ঠানে উপস্থিতি যাচাইয়ের জন্য অ্যাপ ব্যবহারের সময় লোকেশন প্রয়োজন। Android আলাদা অনুমতি চাইবে। আপনি চাইলে প্রত্যাখ্যান করতে পারেন। ব্যাকগ্রাউন্ড লোকেশন নেওয়া হবে না।","চালিয়ে যান","এখন নয়");
 if(!accepted)return;
 var camera=await Permissions.CheckStatusAsync<Permissions.Camera>();if(camera!=PermissionStatus.Granted)camera=await Permissions.RequestAsync<Permissions.Camera>();
 var microphone=await Permissions.CheckStatusAsync<Permissions.Microphone>();if(microphone!=PermissionStatus.Granted)microphone=await Permissions.RequestAsync<Permissions.Microphone>();
 var location=await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();if(location!=PermissionStatus.Granted)location=await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
 if(camera!=PermissionStatus.Granted||microphone!=PermissionStatus.Granted||location!=PermissionStatus.Granted)await DisplayAlertAsync("সব অনুমতি পাওয়া যায়নি","অনুমতি না দিলে সংশ্লিষ্ট হাজিরা ফিচার কাজ নাও করতে পারে। পরে উপরের অনুমতি বাটন থেকে চেষ্টা করুন। Android আর প্রশ্ন না দেখালে ফোনের Settings থেকে নয়াটোলা মাদ্রাসা অ্যাপের প্রয়োজনীয় অনুমতি দিন।","ঠিক আছে");
 }catch{await DisplayAlertAsync("অনুমতি","অনুমতি নেওয়া যায়নি। পরে উপরের অনুমতি বাটন থেকে চেষ্টা করুন।","ঠিক আছে");}finally{permissionFlow=false;}
 }
 protected override bool OnBackButtonPressed(){if(contact.IsVisible){Load(InstitutionConfig.HomeUrl);return true;}if(web.CanGoBack){web.GoBack();return true;}return base.OnBackButtonPressed();}
}
