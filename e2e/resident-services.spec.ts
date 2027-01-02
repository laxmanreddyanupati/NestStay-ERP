import {test,expect, type Page} from "@playwright/test";
import {readFileSync} from "node:fs";

const web=process.env.E2E_WEB??"http://localhost:5179";
const api=process.env.E2E_API??"http://localhost:5069/api/";
const pages=["Home","Services","Weekly Food Menu","My Room & Bed","Rent & Payments","Laundry Requests","Housekeeping","Complaints","Electricity Charges","Amenities","Visitor Requests","Announcements","Vacating Requests","My Profile","My Documents"];
const isoDay=new Intl.DateTimeFormat("sv-SE",{timeZone:"Asia/Kolkata"}).format(new Date());
const suite=process.env.NESTSTAY_LOCAL_RESIDENT_TEST==="1";

test("resident service workflows and responsive screenshots",async({page,request})=>{
 test.skip(!suite,"Run against the disposable local resident test database.");
 test.setTimeout(240000);
 const errors:string[]=[];
 page.on("pageerror",e=>errors.push(e.message));
 const owner=await request.post(api+"auth/login",{data:{email:"owner@neststay.local",password:"NestStay@123"}});expect(owner.ok()).toBeTruthy();
 const ownerHeaders={Authorization:"Bearer "+(await owner.json()).accessToken};
 let password="Resident@123";
 let resident=await request.post(api+"auth/login",{data:{email:"resident@neststay.local",password}});
 const newPassword="ResidentLocal@321";
 if(!resident.ok()){password=newPassword;resident=await request.post(api+"auth/login",{data:{email:"resident@neststay.local",password}})}
 expect(resident.ok()).toBeTruthy();
 const resHeaders={Authorization:"Bearer "+(await resident.json()).accessToken};
 const me=await (await request.get(api+"auth/me",{headers:resHeaders})).json();
 if(me.mustChangePassword){expect((await request.post(api+"auth/change-password",{headers:resHeaders,data:{currentPassword:password,newPassword}})).ok()).toBeTruthy();password=newPassword}
 const snap=await (await request.get(api+"resident/dashboard",{headers:resHeaders})).json();
 const dataDate=isoDay;
 const fixtures:[string,Record<string,string>,boolean][]=[
 ["menu",{day:new Date().toLocaleDateString("en-US",{weekday:"long",timeZone:"Asia/Kolkata"}),breakfast:"Vegetable upma",lunch:"Thali with seasonal vegetables",dinner:"Paneer and roti",breakfastTime:"08:00",lunchTime:"13:00",dinnerTime:"19:30"},false],
 ["notices",{subject:"Dining hall hours",details:"Dinner service begins at 7:30 pm.",category:"Dining"},false],
 ["electricity",{room:snap.room.number,previous:"100",current:"136",rate:"8",date:dataDate},true],
 ["parcels",{room:snap.room.number,resident:snap.profile.name,courier:"Reception delivery",receivedBy:"Reception",date:dataDate},true],
 ["amenities",{name:"Fitness studio",category:"Gym",location:"First floor",details:"Cardio and strength equipment"},false]];
 for(const [module,data,personal] of fixtures){const result=await request.post(api+"records/"+module,{headers:ownerHeaders,data:{data,propertyId:snap.room.propertyId,residentId:personal?snap.profile.id:null}});
 expect(result.ok(),module+" "+await result.text()).toBeTruthy();
 if(["menu","notices"].includes(module)){const id=(await result.json()).id;expect((await request.patch(api+"records/"+module+"/"+id,{headers:ownerHeaders,data:{status:"Published"}})).ok()).toBeTruthy()}}
 const invoice=snap.invoices[0];if(invoice?.balance>=1&&!invoice.payments.length){const paid=await request.post(api+"payments",{headers:ownerHeaders,data:{invoiceId:invoice.id,amount:1,method:"Cash",paidOn:dataDate,reference:"Local resident portal check"}});expect(paid.ok(),await paid.text()).toBeTruthy()}
 await page.goto(web);await page.getByRole("button",{name:"Resident Login"}).click();await page.getByLabel("Email",{exact:true}).fill("resident@neststay.local");await page.getByLabel("Password",{exact:true}).fill(password);await page.getByRole("button",{name:"Sign in",exact:true}).click();
 await expect(page.getByRole("button",{name:"Resident Login"})).toHaveCount(0);
 async function navigate(p:Page,name:string){
  await p.getByLabel("Resident navigation").selectOption(name);
  if(name!=="Home")await expect(p.getByRole("heading",{name,exact:true})).toBeVisible();
 }
 for(const device of ["desktop","mobile"]){
 await page.setViewportSize(device==="desktop"?{width:1440,height:960}:{width:390,height:844});
 for(const name of pages){await test.step(device+" "+name,async()=>{
 await navigate(page,name);
 if(name==="Rent & Payments"){await expect(page.getByText("Outstanding dues",{exact:true}).first()).toBeVisible();for(const label of ["Download invoice","Download receipt"]){const download=page.waitForEvent("download");await page.getByRole("button",{name:label}).first().click();expect((await download).suggestedFilename()).toMatch(/\.pdf$/)}}
 if(name==="Electricity Charges")await expect(page.getByText("136 kWh").first()).toBeVisible();
 if(device==="desktop"&&["Laundry Requests","Housekeeping","Complaints","Visitor Requests","Vacating Requests"].includes(name)){
 const form=page.locator(".rs-form");if(await form.locator("[name=subject]").count())await form.locator("[name=subject]").fill(name==="Maintenance"?"Leaking tap":name+" service");
 if(await form.locator("[name=details]").count())await form.locator("[name=details]").fill("Please coordinate with reception.");
 if(await form.locator("[name=date]").count())await form.locator("[name=date]").fill(dataDate);
 if(name==="Laundry Requests")await form.getByLabel(/^Shirts/).fill("3");
 if(name==="Visitor Requests"){await form.locator("[name=name]").fill("Guest at reception");await form.locator("[name=phone]").fill("9000000011")}
 if(name==="Complaints"){await form.getByRole("button",{name:"Plumbing"}).click();await form.locator("input[type=file]").setInputFiles({name:"maintenance.jpg",mimeType:"image/jpeg",buffer:readFileSync("public/stay/room.jpg")})}
 const submit=form.getByRole("button",{name:"Submit request"});
 if(await submit.isVisible()){await submit.click();await expect(page.getByRole("status").filter({hasText:"Request submitted"})).toBeVisible()}
 else await expect(page.getByText("You have given notice.",{exact:false})).toBeVisible();
 }
 await expect.poll(()=>page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBeTruthy();
 await page.screenshot({path:"test-results/screens/resident-"+device+"-"+name.toLowerCase().replace(/[^a-z]+/g,"-")+".png",fullPage:true});
 })}}
 expect(errors).toEqual([]);
});
