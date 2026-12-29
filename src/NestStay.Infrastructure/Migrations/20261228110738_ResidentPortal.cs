using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NestStay.Infrastructure;

#nullable disable

namespace NestStay.Infrastructure.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(NestStayDbContext))]
    [Migration("20261228110738_ResidentPortal")]
    public partial class ResidentPortal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(name:"MustChangePassword",table:"AspNetUsers",type:"bit",nullable:false,defaultValue:false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name:"MustChangePassword",table:"AspNetUsers");
        }
    }
}
