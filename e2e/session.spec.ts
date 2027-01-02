import {test,expect} from '@playwright/test'
import {API} from './controls'
test('Session renews once and logout revokes the replacement',async({page,request})=>{
 await page.goto('/')
 await page.getByRole('button',{name:'Sign in'}).click()
 await expect(page.getByText('Occupancy rate')).toBeVisible()
 const old=await page.evaluate(()=>{
   sessionStorage.setItem('neststay_token','invalid')
   return sessionStorage.getItem('neststay_refresh')
 })
 let rotations=0
 page.on('request',r=>{if(r.method()==='POST'&&r.url().endsWith('/auth/refresh'))rotations++})
 await page.reload()
 await expect(page.getByText('Occupancy rate')).toBeVisible()
 expect(rotations).toBe(1)
 const current=await page.evaluate(()=>sessionStorage.getItem('neststay_refresh'))
 expect(current!==old && !!current).toBeTruthy()
 await page.getByRole('button',{name:'Account menu'}).click()
 await page.getByRole('button',{name:'Sign out'}).click()
 await expect(page.getByRole('button',{name:'Sign in'})).toBeVisible()
 for(const refreshToken of [old,current]){
 const response=await request.post(API+'auth/refresh',{data:{refreshToken}})
 expect(response.status()).toBe(401)
 }
})

