#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#undef GetCurrentTime
#include <windows.ui.xaml.hosting.desktopwindowxamlsource.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Controls.Primitives.h>
#include <winrt/Windows.UI.Xaml.Hosting.h>
#include <winrt/Windows.UI.Xaml.Markup.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Media.Imaging.h>
#include <winrt/Windows.Storage.h>
#include <winrt/Windows.Storage.Streams.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <cstdio>
#include <iostream>
#include <filesystem>
#include <fstream>
#include <algorithm>
#include <sstream>
#include <vector>

using namespace winrt;
using namespace Windows::Foundation;
using namespace Windows::UI::Xaml;
using namespace Windows::UI::Xaml::Controls;
using namespace Windows::UI::Xaml::Hosting;
using namespace Windows::UI::Xaml::Media;
namespace fs = std::filesystem;

void pump(int ms) {
    auto end = GetTickCount64() + ms;
    do {
        MSG message;
        while (PeekMessage(&message, nullptr, 0, 0, PM_REMOVE)) {
            TranslateMessage(&message);
            DispatchMessage(&message);
        }
        if (GetTickCount64() >= end) break;
        MsgWaitForMultipleObjects(0,nullptr,FALSE,5,QS_ALLINPUT);
    } while (true);
}

template<typename T>
auto finish(T const& operation) {
    auto deadline=GetTickCount64()+8000;
    while(operation.Status()==AsyncStatus::Started && GetTickCount64()<deadline) pump(8);
    if(operation.Status()==AsyncStatus::Started) throw std::runtime_error("WinRT timeout");
    return operation.GetResults();
}

void render(FrameworkElement const& body, fs::path const& prefix, int w, int h) {
    using namespace Windows::UI::Xaml::Media::Imaging;
    using namespace Windows::Storage::Streams;
    using namespace Windows::Graphics::Imaging;
    auto result=RenderTargetBitmap();
    finish(result.RenderAsync(body,w,h));
    auto pixels=finish(result.GetPixelsAsync());
    auto width=result.PixelWidth(), height=result.PixelHeight();
    if(!width || !height || pixels.Length()!=width*height*4) throw std::runtime_error("invalid pixels");
    InMemoryRandomAccessStream output;
    auto png=finish(BitmapEncoder::CreateAsync(BitmapEncoder::PngEncoderId(),output));
    png.SetPixelData(BitmapPixelFormat::Bgra8,BitmapAlphaMode::Premultiplied,
                     width,height,96,96,{pixels.data(),pixels.data()+pixels.Length()});
    finish(png.FlushAsync());
    DataReader reader(output.GetInputStreamAt(0));
    auto sz=finish(reader.LoadAsync(static_cast<uint32_t>(output.Size())));
    std::vector<uint8_t> bytes(sz);
    reader.ReadBytes(bytes);
    auto path=prefix;
    path+=L"-"+std::to_wstring(w)+L".png";
    std::ofstream file(path,std::ios::binary);
    file.write(reinterpret_cast<char*>(bytes.data()),sz);
    if (!file) throw std::runtime_error("write PNG failed");
}

int walk(DependencyObject const& node, UIElement const& root, float width) {
    int fail = 0;
    auto element = node.try_as<FrameworkElement>();
    if (element && (element.Visibility() == Visibility::Collapsed || element.Opacity() == 0)) return 0;
    if (element && (element.Name()==L"Status" || node.try_as<Button>() || node.try_as<HyperlinkButton>() || node.try_as<TextBox>() || node.try_as<PasswordBox>())) {
        auto pos = element.TransformToVisual(root).TransformPoint({0,0});
        auto size = element.ActualSize();
        bool bad = size.x < 1 || size.y < 1 || pos.X < -0.5f || pos.X + size.x > width + 0.5f;
        std::cout << (bad ? "OVERFLOW " : "control ") << to_string(element.Name()) << " XYWH=" <<
            pos.X << "," << pos.Y << "," << size.x << "," << size.y << "\n";
        if (element.Name()==L"Status") {
            auto text=element.as<TextBlock>();
            if (text.IsTextTrimmed() || element.ActualWidth() > width) bad=true;
        }
        if(bad) ++fail;
    }
    int count = VisualTreeHelper::GetChildrenCount(node);
    for(int i=0;i<count;++i) fail += walk(VisualTreeHelper::GetChild(node,i),root,width);
    return fail;
}

int wmain(int argc,wchar_t**argv) {
    SetErrorMode(SEM_NOGPFAULTERRORBOX|SEM_FAILCRITICALERRORS);
    try {
        init_apartment(apartment_type::single_threaded);
        auto manager=WindowsXamlManager::InitializeForCurrentThread();
        auto host=CreateWindowExW(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE,L"STATIC",L"HyPlayer isolated layout regression",
            WS_OVERLAPPEDWINDOW,0,0,1280,960,nullptr,nullptr,GetModuleHandle(nullptr),nullptr);
        if(!host) throw_last_error();
        int errors = 0;
        {
            auto island=DesktopWindowXamlSource();
            auto bridge=island.as<IDesktopWindowXamlSourceNative>();
            check_hresult(bridge->AttachToWindow(host));
            HWND surface{};
            check_hresult(bridge->get_WindowHandle(&surface));
            for(int index=1; index<argc; ++index) {
                std::ifstream input(fs::path(argv[index]),std::ios::binary);
                std::ostringstream text;
                text<<input.rdbuf();
                if (!input) return 3;
                std::cout<<"page "<<fs::path(argv[index]).filename().string()<<"\n";
                auto body=Markup::XamlReader::Load(to_hstring(text.str())).as<FrameworkElement>();
                island.Content(body);
                if (auto logo=body.FindName(L"PreviewLogo").try_as<Image>()) {
                    auto file=finish(Windows::Storage::StorageFile::GetFileFromPathAsync(fs::absolute("logo.png").wstring()));
                    auto stream=finish(file.OpenReadAsync());
                    Imaging::BitmapImage bitmap;
                    finish(bitmap.SetSourceAsync(stream));
                    logo.Source(bitmap);
                }
                bool local=bool(body.FindName(L"Status"));
                auto name=fs::path(argv[index]).stem().wstring();
                if (local != (name == L"local")) throw std::runtime_error("status binding missing");
                if (!local && (!body.FindName(L"Actions") || !body.FindName(L"Address")))
                    throw std::runtime_error("playlist entry missing");
                if (local && (!body.FindName(L"Playall") || !body.FindName(L"Refresh") || !body.FindName(L"LocalFilter")))
                    throw std::runtime_error("local library controls missing");
                for(int w: {320,390,640,1000}) {
                    int h=680;
                    SetWindowPos(surface, nullptr,0,0,w,h,SWP_NOZORDER|SWP_NOACTIVATE);
                    body.Width(w); body.Height(h);
                    body.RequestedTheme(w==640 || w==320 ? ElementTheme::Light : ElementTheme::Dark);
                    pump(50);
                    body.Measure({(float)w,(float)h});
                    body.Arrange({0,0,(float)w,(float)h});
                    body.UpdateLayout();
                    for (auto key : {L"Actions",L"Shortcuts"}) {
                        auto group=body.FindName(key).try_as<StackPanel>();
                        if (group) group.Orientation(group.ActualWidth() < (std::wstring(key)==L"Actions" ? 370 : 270)
                            ? Orientation::Vertical : Orientation::Horizontal);
                    }
                    body.UpdateLayout();
                    pump(30);
                    std::cout<<"measure "<<w<<"x"<<h<<" result "<<body.ActualWidth()<<"x"<<body.ActualHeight()<<"\n";
                    errors += walk(body,body,static_cast<float>(w));
                    if(w==320 || w==390 || w==640) render(body,fs::path(argv[index]).stem(),w,h);
                }
                island.Content(nullptr);
            }
            island.Close();
        }
        DestroyWindow(host);
        manager.Close();
        pump(40);
        std::cout<<"layout errors="<<errors<<"\n";
        return errors?2:0;
    } catch(hresult_error const& e) {
        std::cerr << "WinRT error "<<std::hex<<unsigned(e.code())<<" "<<to_string(e.message())<<"\n";
        return 1;
    } catch(std::exception const& e) { std::cerr<<e.what()<<"\n";return 1; }
}
