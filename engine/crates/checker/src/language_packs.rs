pub(crate) struct LanguagePack {
    pub tag: &'static str,
    pub markers: &'static str,
    pub spelling: &'static [(&'static str, &'static str)],
    pub grammar: &'static [(&'static str, &'static str)],
    pub clarity: &'static [(&'static str, &'static str)],
    pub rule_ids: [&'static str; 4],
}

macro_rules! pack {
    ($tag:literal, $markers:literal, $spelling:expr, $grammar:expr, $clarity:expr) => {
        LanguagePack {
            tag: $tag,
            markers: $markers,
            spelling: &$spelling,
            grammar: &$grammar,
            clarity: &$clarity,
            rule_ids: [
                concat!($tag, "-spelling"),
                concat!($tag, "-grammar"),
                concat!($tag, "-punctuation"),
                concat!($tag, "-clarity"),
            ],
        }
    };
}

pub(crate) const PACKS: [LanguagePack; 20] = [
    pack!(
        "de",
        "wir ihr ist sind zum jetzigen zeitpunkt und nicht für haben heute möchten gründlich geprüft entwurf bitte nächste noch nach der das dem den rechnung fertig aber unterschrift fehlt vielen dank ihre schnelle antwort die des ein eine einer einen von auf mit im zu sich aus war wurde wurden bei hatte durch auch sie als zwischen mehr dieser oder einem über werden",
        [
            ("warscheinlich", "wahrscheinlich"),
            ("vieleicht", "vielleicht"),
            ("nähmlich", "nämlich"),
            ("entgültig", "endgültig"),
            ("interresant", "interessant")
        ],
        [
            ("wir ist", "wir sind"),
            ("ich sind", "ich bin"),
            ("ihr bist", "ihr seid")
        ],
        [
            ("zum jetzigen zeitpunkt", "jetzt"),
            ("aus diesem grund", "deshalb")
        ]
    ),
    pack!(
        "it",
        "siamo sono nel dello della degli anche oppure verranno questo questa oggi abbiamo vogliamo attuale dobbiamo possiamo il non per inviare consegna domani ieri riunione riunioni documento rinviata rimasti appuntamento che delle dei gli alle dalla nella sul nelle viene era fu con lui suo sua alla come più dopo essere dal tra stati stato stata durante quindi quando",
        [
            ("perchè", "perché"),
            ("pò", "po’"),
            ("sopratutto", "soprattutto"),
            ("qual'è", "qual è"),
            ("azzione", "azione")
        ],
        [
            ("noi è", "noi siamo"),
            ("loro siamo", "loro sono"),
            ("tu sono", "tu sei")
        ],
        [("al fine di", "per"), ("nel momento attuale", "ora")]
    ),
    pack!(
        "pt",
        "nós eles elas são estamos vocês também amanhã então não hoje muito precisamos finalidade ainda já envio reunião reuniões cópias cópia podem documento uma das antes pelo pela durante relatório pagamento foi enviado obrigado obrigada prazo recebemos ficheiro que os aos dos nas nos ao da do na como mais com sua seu seus suas foram ser era ele ela isso mas entre sobre após onde segundo havia mesmo quando pelas pelos",
        [
            ("concerteza", "com certeza"),
            ("excessão", "exceção"),
            ("previlégio", "privilégio"),
            ("ancioso", "ansioso"),
            ("reinvindicar", "reivindicar")
        ],
        [
            ("nós está", "nós estamos"),
            ("eles estamos", "eles estão"),
            ("elas somos", "elas são")
        ],
        [("com a finalidade de", "para"), ("no dia de hoje", "hoje")]
    ),
    pack!(
        "tr",
        "biz onlar bu için değil bugün yarın çünkü şimdi sebep nedenle lütfen dosyayı raporu göndereceğiz toplantı gerekiyor rapor hazır üzere bana bir ve ile olan daha ancak olarak sonra kadar yılında gibi tarafından onun önce zaman bazı arasında çok hem diğer üzerine rağmen sadece iki büyük olduğu",
        [
            ("yanlız", "yalnız"),
            ("yalnış", "yanlış"),
            ("herkez", "herkes"),
            ("şöför", "şoför"),
            ("traş", "tıraş")
        ],
        [
            ("biz gönderiyorum", "biz gönderiyoruz"),
            ("siz hazırım", "siz hazırsınız"),
            ("biz hazırdır", "biz hazırız")
        ],
        [
            ("şu an itibarıyla", "şu anda"),
            ("bu sebepten dolayı", "bu nedenle")
        ]
    ),
    pack!(
        "pl",
        "jest jesteśmy będą możemy proszę przed żeby oraz dziś dzisiaj jutro obecnej obecnie wysłać sprawdzić tego dokument plik gotowy mamy chcemy się nie przez który która które jego była było był były jednak już może również między tylko roku jako przy bardzo dla ich także niż podczas został jeśli aby według tym będzie",
        [
            ("napewno", "na pewno"),
            ("wogóle", "w ogóle"),
            ("wziąść", "wziąć"),
            ("muj", "mój"),
            ("spowrotem", "z powrotem")
        ],
        [
            ("my jest", "my jesteśmy"),
            ("oni jesteśmy", "oni są"),
            ("wy jesteś", "wy jesteście")
        ],
        [
            ("w chwili obecnej", "obecnie"),
            ("w dniu dzisiejszym", "dzisiaj")
        ]
    ),
    pack!(
        "nl",
        "wij zijn jullie hebben kunnen willen graag vandaag morgen omdat daarom deze het een voor moeten bestand sturen verslag klaar controleren terwijl",
        [
            ("onmiddelijk", "onmiddellijk"),
            ("mischien", "misschien"),
            ("sowiso", "sowieso"),
            ("meschien", "misschien"),
            ("enthousiastme", "enthousiasme")
        ],
        [
            ("wij is", "wij zijn"),
            ("jullie ben", "jullie zijn"),
            ("wij ben", "wij zijn")
        ],
        [("op dit moment", "nu"), ("met als doel om", "om")]
    ),
    pack!(
        "cs",
        "jsme jste jsou jako když nebo také ještě dnes nyní důvodu třeba prosím můžeme zítra pošleme zprávu zpráva připravený potřebujeme soubor kvůli současné době máme kopií zprávy české přes před že se si byl byla bylo byly který která které při mezi jeho jejich podle velmi může není než roku však protože již pouze další až měl během bude jeden své více proti poté",
        [
            ("vyjímka", "výjimka"),
            ("samozdřejmě", "samozřejmě"),
            ("téměřř", "téměř"),
            ("skouška", "zkouška")
        ],
        [
            ("my jsem", "my jsme"),
            ("vy jsme", "vy jste"),
            ("oni jsme", "oni jsou")
        ],
        [("v současné době", "nyní"), ("z tohoto důvodu", "proto")]
    ),
    pack!(
        "uk",
        "ми вони це вже зараз щоб після будь ласка сьогодні завтра звіт надішлемо можемо підготувати документ потреби необхідності готові файл вчасно",
        [
            ("будьласка", "будь ласка"),
            ("нажаль", "на жаль"),
            ("доречі", "до речі"),
            ("взагаліто", "взагалі-то")
        ],
        [
            ("вони працює", "вони працюють"),
            ("ми працює", "ми працюємо"),
            ("вони планує", "вони планують")
        ],
        [
            ("на даний момент", "зараз"),
            ("у разі необхідності", "за потреби")
        ]
    ),
    pack!(
        "vi",
        "chúng tôi bạn được không sẽ ngày hôm nay hiện tại vì nhưng cần hãy tài liệu bản gửi trước báo cáo chuẩn bị rất đang",
        [
            ("chẵng", "chẳng"),
            ("sẳn", "sẵn"),
            ("ngĩa", "nghĩa"),
            ("nửaa", "nữa")
        ],
        [
            ("đã đã gửi", "đã gửi"),
            ("sẽ sẽ kiểm tra", "sẽ kiểm tra"),
            ("không không thể hoàn thành", "không thể hoàn thành")
        ],
        [
            ("vào thời điểm hiện tại", "hiện tại"),
            ("vào ngày hôm nay", "hôm nay")
        ]
    ),
    pack!(
        "hu",
        "vagyunk vannak ebben jelenlegi ma majd holnap ezért azonban még már most kérjük hamarosan küldjük jelentést egy szeretnénk szükség tervezetet mert pillanatban van jelentésből példány példányunk számára elküldjük napon óráig ennek szerint ellenőrizzük kell",
        [
            ("muszály", "muszáj"),
            ("eggyütt", "együtt"),
            ("mindíg", "mindig"),
            ("teljessen", "teljesen")
        ],
        [
            ("mi készen van", "mi készen vagyunk"),
            ("ők vagyunk", "ők vannak"),
            ("ti vagyok", "ti vagytok")
        ],
        [("a jelenlegi pillanatban", "most"), ("a mai napon", "ma")]
    ),
    pack!(
        "sv",
        "och är det vi ni inte också ska skickar måste rapporten idag dag imorgon därför just syfte behöver dokumentet färdig för närvarande enligt kopia kopior till av före klockan att som ett hade var från eller med sig han hon efter om men mot sin sina sitt vid sedan även blev skulle kan vilket andra än denna detta finns honom hennes deras mellan genom mycket",
        [
            ("igentligen", "egentligen"),
            ("självklartt", "självklart"),
            ("ytterliggare", "ytterligare"),
            ("ofentlig", "offentlig"),
            ("komunikation", "kommunikation")
        ],
        [
            ("ett rapport", "en rapport"),
            ("ett vecka", "en vecka"),
            ("en dokument", "ett dokument")
        ],
        [("för närvarande", "just nu"), ("i syfte att", "för att")]
    ),
    pack!(
        "ro",
        "noi suntem sunt este pentru însă către acum prezent actual astăzi mâine trebuie avem trimitem raportul documentul pregătit vă rog după și",
        [
            ("defapt", "de fapt"),
            ("multumesc", "mulțumesc"),
            ("impresionază", "impresionează"),
            ("cunoștiință", "cunoștință")
        ],
        [
            ("noi este pregătiți", "noi suntem pregătiți"),
            ("tu sunt pregătit", "tu ești pregătit"),
            ("ei este pregătiți", "ei sunt pregătiți")
        ],
        [
            ("la momentul actual", "în prezent"),
            ("cu scopul de a", "pentru a")
        ]
    ),
    pack!(
        "id",
        "kami mereka adalah sudah belum tidak untuk dengan akan sekarang saat ini tujuan harus besok telah laporan dokumen mohon sudah segera rapat siap jadwal dan yang dari pada oleh sebagai dalam juga ke bahwa karena antara sendiri tersebut hanya lebih ada bisa menjadi itu banyak orang dua secara setelah tahun atau seperti sebuah",
        [
            ("aktip", "aktif"),
            ("resiko", "risiko"),
            ("ijin", "izin"),
            ("sekedar", "sekadar"),
            ("merubah", "mengubah")
        ],
        [
            ("di kirim", "dikirim"),
            ("di periksa", "diperiksa"),
            ("di siapkan", "disiapkan")
        ],
        [
            ("pada saat ini", "saat ini"),
            ("dengan tujuan untuk", "untuk")
        ]
    ),
    pack!(
        "sk",
        "sme ste sú nie dnes teraz môžeme chcem preto prosím zajtra pošleme správu pripravené potrebujeme súčasnej dobe tohto dôvodu súbor pretože ešte tiež kópií správy máme pre včas pred",
        [
            ("vynimka", "výnimka"),
            ("samozrejmne", "samozrejme"),
            ("štandartný", "štandardný"),
            ("súčastný", "súčasný"),
            ("skvelíe", "skvelé")
        ],
        [
            ("my som", "my sme"),
            ("vy sme", "vy ste"),
            ("oni sme", "oni sú")
        ],
        [("v súčasnej dobe", "teraz"), ("z tohto dôvodu", "preto")]
    ),
    pack!(
        "da",
        "vi og det ikke bliver vores jeres skal måske venligst være møde i eftermiddag nuværende tidspunkt henblik sendes sender af rapporten klar inden kan mødes mødet uge ugen uger gennemgå efter klokken",
        [
            ("selvfølig", "selvfølgelig"),
            ("aligevel", "alligevel"),
            ("præsentasion", "præsentation"),
            ("månede", "måned")
        ],
        [
            ("et uge", "en uge"),
            ("et dag", "en dag"),
            ("en dokument", "et dokument")
        ],
        [
            ("på nuværende tidspunkt", "nu"),
            ("med henblik på at", "for at")
        ]
    ),
    pack!(
        "fi",
        "me olemme eivät tämä koska mutta varten myös tänään tänne huomenna nyt tällä tässä raportti tiedosto lähettää lähetämme voimme tarkistaa valmis valmiina jotta ajanhetkellä meillä kopiota raportista tämän päivän aikana raportin ennen kello tekee tehdään nämä heillä oli ovat että kuin kanssa sitä jossa joka jälkeen mukaan hän hänen ensimmäinen ollut sillä hänet sekä kun jotka niiden vuonna alueella yksi muita vain niin kaikki sen vuoksi vaan vaikka heitä ja ei tai jos voi onkin vielä sitten myöhemmin silloin tulee heidän sai paljon missä mikä siitä kuitenkin itse eikä sama muut kautta jolloin kaksi enemmän ilman olivat ole esimerkiksi suuri hyvin ensimmäisen kunnes siksi lisäksi miten aina kuten niitä yhdessä toisen samalla",
        [
            ("tarkotuksella", "tarkoituksella"),
            ("enään", "enää"),
            ("erinlainen", "erilainen"),
            ("niinkuin", "niin kuin")
        ],
        [
            ("me on valmiita", "me olemme valmiita"),
            ("he olen", "he ovat"),
            ("te olemme", "te olette")
        ],
        [
            ("tällä ajanhetkellä", "nyt"),
            ("tämän päivän aikana", "tänään")
        ]
    ),
    pack!(
        "nb",
        "vi og det ikke blir våre deres skal kanskje vennligst være møte etterpå nåværende formål sender sendes av rapporten klar innen kan trenger gjerne uke uken uker gjennomgå møtet vårt ønsker nå",
        [
            ("selvfølgeli", "selvfølgelig"),
            ("desverre", "dessverre"),
            ("alikevel", "allikevel"),
            ("komunikasjon", "kommunikasjon"),
            ("interresant", "interessant")
        ],
        [
            ("et uke", "en uke"),
            ("et dag", "en dag"),
            ("en dokument", "et dokument")
        ],
        [
            ("på nåværende tidspunkt", "nå"),
            ("med det formål å", "for å")
        ]
    ),
    pack!(
        "tl",
        "ang mga kami tayo sila ngayon bukas upang ngunit mayroon hindi maaari mangyaring ipadala kailangan ulat para kasalukuyang panahon araw bago sa ng",
        [
            ("puwdi", "puwede"),
            ("kailngan", "kailangan"),
            ("talga", "talaga"),
            ("kinakailngan", "kinakailangan"),
            ("maari", "maaari")
        ],
        [
            ("mga mga dokumento", "mga dokumento"),
            ("ang ang ulat", "ang ulat"),
            ("sa sa opisina", "sa opisina")
        ],
        [
            ("sa kasalukuyang panahon", "sa ngayon"),
            ("sa araw na ito", "ngayong araw")
        ]
    ),
    pack!(
        "ko",
        "",
        [
            ("됬습니다", "됐습니다"),
            ("됬어요", "됐어요"),
            ("어의없다", "어이없다"),
            ("몇일", "며칠")
        ],
        [
            ("할수 있습니다", "할 수 있습니다"),
            ("볼수 있습니다", "볼 수 있습니다"),
            ("확인할수 있습니다", "확인할 수 있습니다")
        ],
        [
            ("이와 같은 이유로", "이 때문에"),
            ("현 시점에서는", "지금은")
        ]
    ),
    pack!(
        "hi",
        "है हैं में के की से को यह वह मैं हम आप कृपया भेजेंगे दस्तावेज़ रिपोर्ट करेंगे अभी आज कल समय तक चाहिए तैयार लिए",
        [
            ("कृप्या", "कृपया"),
            ("आर्शीवाद", "आशीर्वाद"),
            ("क्यूंकि", "क्योंकि"),
            ("अत्याधिक", "अत्यधिक"),
            ("उज्जवल", "उज्ज्वल")
        ],
        [
            ("आप है", "आप हैं"),
            ("हम है", "हम हैं"),
            ("आप तैयार है", "आप तैयार हैं"),
            ("हम तैयार है", "हम तैयार हैं")
        ],
        [("वर्तमान समय में", "इस समय"), ("इस कारण से", "इस कारण")]
    ),
];
