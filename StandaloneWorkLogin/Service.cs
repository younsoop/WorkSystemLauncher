namespace WorkSystemLauncher;

internal record Service(string Key, string Name, string Emoji, string Address, int Tint, int Ink,
    string? CertificateButton = null, string? SaeolLink = null)
{
    public override string ToString() => Name;
    internal bool SupportsSavedLogin => Key is "onmail" or "message" or "overtime" or "sharing";
    internal static readonly Service[] All =
    [
        new("onmail", "온메일", "✉️", "https://onmail.go.kr/index.ds", 0xF4EFFB, 0x513478, "공동인증서 선택하기", "온메일"),
        new("mail", "공직자통합메일", "📬", "https://mail.korea.kr/", 0xEDF5FF, 0x194678, "인증서 로그인", "공직자통합메일"),
        new("message", "문자전송시스템", "💬", "http://109.1.0.113:12309/login.do", 0xEAF7F3, 0x175445),
        new("overtime", "초과근무시스템", "⏱️", "http://109.1.0.127/login", 0xFFF4E5, 0x704915),
        new("sharing", "행정정보공동이용", "📁", "https://next.share.go.kr/", 0xE8F3F8, 0x245668, "인증서 로그인", SaeolLink: "행정정보공동이용"),
        new("learning", "사이버학습센터", "🎓", "https://jeonju.ubob.com/Account/Login", 0xEEF3DF, 0x3E5720)
    ];
}


