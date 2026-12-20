using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Idara.Api.Migrations
{
    /// <inheritdoc />
    public partial class Posts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Posts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Kind = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Published = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: true),
                    Title = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TitleUr = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Text = table.Column<string>(type: "longtext", maxLength: 10000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TextUr = table.Column<string>(type: "longtext", maxLength: 10000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Link = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Pictures = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Posts", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_Kind_Published_Date",
                table: "Posts",
                columns: new[] { "Kind", "Published", "Date" });

            // The news and pictures the website had before the admin panel could post them, so they can be edited there too.
            migrationBuilder.InsertData(
                table: "Posts",
                columns: ["Kind", "Published", "Title", "TitleUr", "Text", "TextUr", "Link", "Pictures"],
                values: new object[,]
                {
                    { "Poster", true, "Shamail-un-Nabi series", "شمائل النبوی سلسلہ", "", "", null!, "[{\"src\":\"/img/seerat.jpg\",\"width\":1000,\"height\":1000}]" },
                    { "Poster", true, "Citizen Emergency Awareness", "شہری ہنگامی آگاہی", "", "", null!, "[{\"src\":\"/img/emergency.jpg\",\"width\":1000,\"height\":1000}]" },
                    { "Poster", true, "Huffaz Education and Digital Leadership", "حفاظ ایجوکیشن اور ڈیجیٹل لیڈرشپ", "", "", null!, "[{\"src\":\"/img/huffaz.jpg\",\"width\":1000,\"height\":1000}]" },
                    { "Photo", true, "Quran recitation by a young student", "ننھے طالب علم کی تلاوت", "", "", null!, "[{\"src\":\"/img/recite.jpg\",\"width\":1080,\"height\":1350}]" },
                    { "Photo", true, "Collecting supplies for ration bags", "راشن کا سامان جمع کرتے ہوئے", "", "", null!, "[{\"src\":\"/img/ration-load.jpg\",\"width\":960,\"height\":720}]" },
                    { "Photo", true, "A gathering at the Idara in Battagram", "بٹگرام میں ادارے کی ایک مجلس", "", "", null!, "[{\"src\":\"/img/majlis.jpg\",\"width\":540,\"height\":960}]" },
                    { "Photo", true, "Monthly Hifz test", "ماہانہ حفظ ٹیسٹ", "", "", null!, "[{\"src\":\"/img/hifz.jpg\",\"width\":1080,\"height\":1080}]" },
                    { "Photo", true, "Packing a ration bag", "راشن بیگ کی تیاری", "", "", null!, "[{\"src\":\"/img/ration-pack.jpg\",\"width\":960,\"height\":720}]" },
                    { "Photo", true, "Half-yearly exams at Battagram", "بٹگرام میں ششماہی امتحانات", "", "", null!, "[{\"src\":\"/img/exams.jpg\",\"width\":540,\"height\":960}]" },
                    { "Photo", true, "Ration bags ready to be given out", "راشن بیگ تقسیم کے لیے تیار", "", "", null!, "[{\"src\":\"/img/ration-bags.jpg\",\"width\":960,\"height\":455}]" },
                    { "News", true, "Citizen Emergency Awareness", "شہری ہنگامی آگاہی", "Simple first aid for the public: press firmly on a bleeding wound with clean cloth and call Rescue 1122.", "عوام کے لیے ابتدائی طبی امداد: خون بہے تو صاف کپڑے سے مضبوط دباؤ دیں اور ریسکیو 1122 کو اطلاع دیں۔", "https://www.facebook.com/Idaratulkhaleel", "[{\"src\":\"/img/emergency.jpg\",\"width\":1000,\"height\":1000}]" },
                    { "News", true, "Shamail-un-Nabi series", "شمائل النبوی سلسلہ", "Posts that share hadith on the blessed habits and character of the Prophet ﷺ.", "نبی کریم ﷺ کی مبارک عادات اور سیرت پر احادیث کا سلسلہ۔", "https://www.facebook.com/Idaratulkhaleel", "[{\"src\":\"/img/seerat.jpg\",\"width\":1000,\"height\":1000}]" },
                    { "News", true, "Huffaz Education and Digital Leadership", "حفاظ ایجوکیشن اور ڈیجیٹل لیڈرشپ", "Admission information for the four-year programme for huffaz.", "حفاظ کے لیے چار سالہ پروگرام میں داخلے کی معلومات۔", "/admissions", "[{\"src\":\"/img/leadership.jpg\",\"width\":1000,\"height\":1000}]" },
                    { "News", true, "Khuddam-ul-Quran meeting", "خدام القرآن کا اجلاس", "The first meeting of Khuddam-ul-Quran Pakistan Al-Alami was held at the Idara, where a district cabinet was formed.", "خدام القرآن پاکستان العالمی کا پہلا اجلاس ادارے میں منعقد ہوا جس میں ضلعی کابینہ تشکیل دی گئی۔", "https://www.facebook.com/reel/1093218246785877/", "[{\"src\":\"/img/majlis.jpg\",\"width\":540,\"height\":960}]" },
                    { "News", true, "Half-yearly exams", "ششماہی امتحانات", "Students at Battagram sat their half-yearly exams. A short video shows the exam hall.", "بٹگرام میں طلبہ کے ششماہی امتحانات منعقد ہوئے۔ ویڈیو میں امتحان کی جھلکیاں دیکھیں۔", "https://www.facebook.com/reel/1865481438147415/", "[{\"src\":\"/img/exams.jpg\",\"width\":540,\"height\":960}]" },
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Posts");
        }
    }
}
